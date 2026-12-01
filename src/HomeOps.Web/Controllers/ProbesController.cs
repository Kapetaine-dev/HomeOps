using HomeOps.Data;
using HomeOps.Data.Monitoring;
using HomeOps.Web.Auth;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace HomeOps.Web.Controllers;

/// <summary>Sondes d'un service (spec §6, §7.2, REQ-S03, REQ-S04, REQ-S09, DEC16).</summary>
public sealed class ProbesController(HomeOpsDbContext db, TimeProvider clock, TargetPolicy policy) : Controller
{
    public const int MaxProbes = 3;
    private const int TlsDefaultInterval = 86_400;

    private sealed record ProbeValues(string Name, ProbeType Type, string Target, int? Port, string? Sni, int Interval, int Timeout,
        short? Expected, short Fail, short Success);

    [HttpGet("services/{serviceId:guid}/probes/new")]
    public async Task<IActionResult> New(Guid serviceId, CancellationToken ct)
    {
        var service = await db.Services.AsNoTracking().FirstOrDefaultAsync(s => s.Id == serviceId, ct);
        return service is null ? NotFound() : View("Edit", new ProbeEditPage(serviceId, service.Name, null, new ProbeForm { Type = nameof(ProbeType.Http) }));
    }

    [HttpPost("services/{serviceId:guid}/probes")]
    public async Task<IActionResult> Create(Guid serviceId, ProbeForm form, CancellationToken ct)
    {
        var service = await db.Services.AsNoTracking().FirstOrDefaultAsync(s => s.Id == serviceId, ct);
        if (service is null)
            return NotFound();
        var values = await ValidateAsync(form, ct);
        if (values is null)
            return EditView(new ProbeEditPage(serviceId, service.Name, null, form));
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        // Au plus 3 sondes actives : le verrou du service sérialise les ajouts concurrents (REQ-S03).
        await db.Database.ExecuteSqlInterpolatedAsync($"SELECT 1 FROM service WHERE id = {serviceId} FOR UPDATE", ct);
        if (await db.Probes.CountAsync(p => p.ServiceId == serviceId && p.RetiredAt == null, ct) >= MaxProbes)
        {
            ModelState.AddModelError(string.Empty, $"Limite atteinte : {MaxProbes} sondes au plus par service.");
            return EditView(new ProbeEditPage(serviceId, service.Name, null, form));
        }
        var probe = new Probe { Id = Guid.CreateVersion7(), ServiceId = serviceId, Name = values.Name, Target = values.Target };
        Apply(probe, values);
        db.Probes.Add(probe);
        db.ProbeStates.Add(new ProbeState { ProbeId = probe.Id });
        Audit.Add(db, clock, ActorType.Admin, "probe.create", AuditOutcome.Success, HttpContext.TraceIdentifier, targetId: probe.Id);
        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);
        return Redirect($"/services/{serviceId}?tab=probes");
    }

    [HttpGet("probes/{id:guid}/edit")]
    public async Task<IActionResult> Edit(Guid id, CancellationToken ct)
    {
        var probe = await db.Probes.AsNoTracking().FirstOrDefaultAsync(p => p.Id == id && p.RetiredAt == null, ct);
        if (probe is null)
            return NotFound();
        var serviceName = await db.Services.Where(s => s.Id == probe.ServiceId).Select(s => s.Name).SingleAsync(ct);
        return View(new ProbeEditPage(probe.ServiceId, serviceName, id, new ProbeForm
        {
            Name = probe.Name, Type = probe.Type.ToString(), Target = probe.Target, Port = probe.Port, Sni = probe.Sni,
            IntervalSeconds = probe.IntervalSeconds, TimeoutSeconds = probe.TimeoutSeconds, ExpectedStatus = probe.ExpectedStatus,
            FailThreshold = probe.FailThreshold, SuccessThreshold = probe.SuccessThreshold, Revision = probe.Revision,
        }));
    }

    /// <summary>
    /// Toute modification crée une révision : les résultats antérieurs ne décident plus (REQ-P10). Changer la cible ou le type
    /// d'une sonde en incident exige une confirmation, puis clôt l'incident en CLOSED, sans courriel (REQ-S09, DEC16).
    /// </summary>
    [HttpPost("probes/{id:guid}")]
    public async Task<IActionResult> Update(Guid id, ProbeForm form, CancellationToken ct)
    {
        var values = await ValidateAsync(form, ct);
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        var probe = await db.Probes.FromSqlInterpolated($"SELECT * FROM probe WHERE id = {id} FOR UPDATE")
            .SingleOrDefaultAsync(p => p.RetiredAt == null, ct);
        if (probe is null)
            return NotFound();
        var serviceName = await db.Services.Where(s => s.Id == probe.ServiceId).Select(s => s.Name).SingleAsync(ct);
        var page = new ProbeEditPage(probe.ServiceId, serviceName, id, form);
        if (values is null)
            return EditView(page);
        if (form.Revision != probe.Revision)
            return EditView(page with { Conflict = true });
        var now = clock.GetUtcNow();
        var replaced = values.Type != probe.Type || values.Target != probe.Target || values.Port != probe.Port || values.Sni != probe.Sni;
        var incident = replaced ? await db.Incidents.FirstOrDefaultAsync(i => i.ProbeId == id
            && (i.Status == IncidentStatus.Open || i.Status == IncidentStatus.Acknowledged), ct) : null;
        if (incident is not null)
        {
            if (!form.ConfirmReplacement)
                return EditView(page with { ConfirmationRequired = true });
            (incident.Status, incident.ClosedAt, incident.ClosureReason) = (IncidentStatus.Closed, now, ClosureReason.ConfigurationReplaced);
            await db.Notifications.Where(n => n.IncidentId == incident.Id && n.State == NotificationState.Pending)
                .ExecuteUpdateAsync(u => u.SetProperty(n => n.State, NotificationState.Canceled), ct);
            Audit.Add(db, clock, ActorType.Admin, "incident.close", AuditOutcome.Success, HttpContext.TraceIdentifier, targetId: incident.Id);
        }
        (probe.Name, probe.Target) = (values.Name, values.Target);
        Apply(probe, values);
        probe.Revision++;
        var state = await db.ProbeStates.SingleAsync(s => s.ProbeId == id, ct);
        (state.FailStreak, state.SuccessStreak, state.FirstFailureAt, state.HealthState) = (0, 0, null, HealthState.Unknown);
        if (replaced)
            (state.TlsEpisodeFingerprint, state.TlsEpisodeStartedAt, state.TlsNotifiedAt) = (null, null, null);
        Audit.Add(db, clock, ActorType.Admin, "probe.update", AuditOutcome.Success, HttpContext.TraceIdentifier, targetId: id);
        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);
        return Redirect($"/services/{probe.ServiceId}?tab=probes");
    }

    /// <summary>Retrait logique : l'historique reste ; refusé tant qu'un incident est actif (spec §14.1).</summary>
    [HttpPost("probes/{id:guid}/retire")]
    public async Task<IActionResult> Retire(Guid id, int revision, CancellationToken ct)
    {
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        var probe = await db.Probes.FromSqlInterpolated($"SELECT * FROM probe WHERE id = {id} FOR UPDATE")
            .SingleOrDefaultAsync(p => p.RetiredAt == null, ct);
        if (probe is null)
            return NotFound();
        if (probe.Revision != revision || await db.Incidents.AnyAsync(i => i.ProbeId == id
                && (i.Status == IncidentStatus.Open || i.Status == IncidentStatus.Acknowledged), ct))
        {
            var reason = probe.Revision != revision ? "conflict" : "incident";
            return Redirect($"/services/{probe.ServiceId}?tab=probes&error={reason}");
        }
        probe.RetiredAt = clock.GetUtcNow();
        Audit.Add(db, clock, ActorType.Admin, "probe.retire", AuditOutcome.Success, HttpContext.TraceIdentifier, targetId: id);
        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);
        return Redirect($"/services/{probe.ServiceId}?tab=probes");
    }

    private static void Apply(Probe probe, ProbeValues v)
    {
        (probe.Type, probe.Port, probe.Sni, probe.IntervalSeconds, probe.TimeoutSeconds) = (v.Type, v.Port, v.Sni, v.Interval, v.Timeout);
        (probe.ExpectedStatus, probe.FailThreshold, probe.SuccessThreshold) = (v.Expected, v.Fail, v.Success);
    }

    /// <summary>Champs du §6.1 et bornes du §7.2 ; les valeurs omises prennent les défauts de l'instance.</summary>
    private async Task<ProbeValues?> ValidateAsync(ProbeForm form, CancellationToken ct)
    {
        var settings = await db.InstanceSettings.AsNoTracking().SingleAsync(ct);
        var name = form.Name?.Trim() ?? "";
        if (name.Length is < 1 or > 80)
            ModelState.AddModelError(nameof(form.Name), "Le nom doit contenir de 1 à 80 caractères.");
        if (!Enum.TryParse<ProbeType>(form.Type, out var type) || !Enum.IsDefined(type))
        {
            ModelState.AddModelError(nameof(form.Type), "Choisissez un type de sonde.");
            return null;
        }
        var http = type == ProbeType.Http;
        var (address, error) = ProbeTargets.Parse(type, form.Target, http ? null : form.Port);
        if (error is not null)
            ModelState.AddModelError(error.Code.StartsWith("PORT") ? nameof(form.Port) : nameof(form.Target), error.Message);
        else if ((await policy.CheckAsync(address!, ct)).Error is { } refused)
            ModelState.AddModelError(nameof(form.Target), refused.Message);
        var sni = type == ProbeType.Tls && !string.IsNullOrWhiteSpace(form.Sni) ? form.Sni.Trim() : null;
        if (sni is not null && (sni.Length > 253 || Uri.CheckHostName(sni) != UriHostNameType.Dns))
            ModelState.AddModelError(nameof(form.Sni), "Le nom SNI doit être un nom d'hôte de 253 caractères au plus.");
        var (min, max) = type == ProbeType.Tls ? (3_600, 86_400) : (30, 3_600);
        var interval = form.IntervalSeconds ?? (type == ProbeType.Tls ? TlsDefaultInterval : settings.DefaultIntervalSeconds);
        if (interval < min || interval > max)
            ModelState.AddModelError(nameof(form.IntervalSeconds), $"L'intervalle doit être compris entre {min} et {max} secondes.");
        var timeout = form.TimeoutSeconds ?? settings.DefaultTimeoutSeconds;
        if (timeout is < 1 or > 15 || timeout >= interval)
            ModelState.AddModelError(nameof(form.TimeoutSeconds), "Le délai doit être compris entre 1 et 15 secondes, et inférieur à l'intervalle.");
        var expected = http ? form.ExpectedStatus ?? 200 : (int?)null;
        if (expected is < 100 or > 599)
            ModelState.AddModelError(nameof(form.ExpectedStatus), "Le statut attendu doit être compris entre 100 et 599.");
        var fail = form.FailThreshold ?? settings.DefaultFailThreshold;
        var success = form.SuccessThreshold ?? settings.DefaultSuccessThreshold;
        if (fail is < 1 or > 10)
            ModelState.AddModelError(nameof(form.FailThreshold), "Le seuil d'échecs doit être compris entre 1 et 10.");
        if (success is < 1 or > 10)
            ModelState.AddModelError(nameof(form.SuccessThreshold), "Le seuil de réussites doit être compris entre 1 et 10.");
        return ModelState.IsValid
            ? new ProbeValues(name, type, form.Target!.Trim(), http ? null : form.Port, sni, interval, timeout, (short?)expected, (short)fail, (short)success)
            : null;
    }

    private ViewResult EditView(ProbeEditPage page)
    {
        Response.StatusCode = page.Conflict || page.ConfirmationRequired ? StatusCodes.Status409Conflict : StatusCodes.Status400BadRequest;
        return View("Edit", page);
    }
}
