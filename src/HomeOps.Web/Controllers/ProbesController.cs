using HomeOps.Data;
using HomeOps.Data.Monitoring;
using HomeOps.Web.Auth;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Npgsql;

namespace HomeOps.Web.Controllers;

/// <summary>Sondes d'un service (spec §6, §7.2, REQ-S03, REQ-S04, REQ-S09, DEC16).</summary>
public sealed class ProbesController(HomeOpsDbContext db, TimeProvider clock, TargetPolicy policy) : Controller
{
    public const int MaxProbes = 3;
    public static readonly TimeSpan CheckSpacing = TimeSpan.FromSeconds(10);
    private const int TlsDefaultInterval = 86_400;

    private sealed record ProbeValues(string Name, ProbeType Type, string Target, int? Port, string? Sni, int Interval, int Timeout,
        short? Expected, short Fail, short Success);

    [HttpGet("services/{serviceId:guid}/probes/new")]
    public async Task<IActionResult> New(Guid serviceId, CancellationToken ct) =>
        await ServiceNameAsync(serviceId, ct) is { } serviceName
            ? View("Edit", new ProbeEditPage(serviceId, serviceName, null, new ProbeForm { Type = nameof(ProbeType.Http) }))
            : NotFound();

    [HttpPost("services/{serviceId:guid}/probes")]
    public async Task<IActionResult> Create(Guid serviceId, ProbeForm form, CancellationToken ct)
    {
        if (await ServiceNameAsync(serviceId, ct) is not { } serviceName)
            return NotFound();
        var values = await ValidateAsync(form, ct);
        if (values is null)
            return EditView(new ProbeEditPage(serviceId, serviceName, null, form));
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        // Au plus 3 sondes actives : le verrou du service sérialise les ajouts concurrents (REQ-S03) ; supprimé entre-temps : 404.
        if (!await db.Services.FromSqlInterpolated($"SELECT * FROM service WHERE id = {serviceId} FOR UPDATE").AnyAsync(ct))
            return NotFound();
        if (await db.Probes.CountAsync(p => p.ServiceId == serviceId && p.RetiredAt == null, ct) >= MaxProbes)
        {
            ModelState.AddModelError(string.Empty, $"Limite atteinte : {MaxProbes} sondes au plus par service.");
            return EditView(new ProbeEditPage(serviceId, serviceName, null, form));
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
        return View(new ProbeEditPage(probe.ServiceId, (await ServiceNameAsync(probe.ServiceId, ct))!, id, new ProbeForm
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
        var page = new ProbeEditPage(probe.ServiceId, (await ServiceNameAsync(probe.ServiceId, ct))!, id, form);
        if (values is null)
            return EditView(page);
        if (form.Revision != probe.Revision)
            return EditView(page with { Conflict = true });
        var now = clock.GetUtcNow();
        var replaced = values.Type != probe.Type || values.Target != probe.Target || values.Port != probe.Port || values.Sni != probe.Sni;
        var incident = replaced ? await ActiveIncident(id).SingleOrDefaultAsync(ct) : null;
        if (incident is not null)
        {
            if (!form.ConfirmReplacement)
                return EditView(page with { ConfirmationRequired = true });
            (incident.Status, incident.ClosedAt, incident.ClosureReason) = (IncidentStatus.Closed, now, ClosureReason.ConfigurationReplaced);
            await CancelPendingAsync(n => n.IncidentId == incident.Id, ct);
            Audit.Add(db, clock, ActorType.Admin, "incident.close", AuditOutcome.Success, HttpContext.TraceIdentifier, targetId: incident.Id);
        }
        (probe.Name, probe.Target) = (values.Name, values.Target);
        Apply(probe, values);
        probe.Revision++;
        probe.NextDueAt = null; // nouvelle configuration observée dans les 10 s, sans attendre l'ancienne échéance
        var state = await db.ProbeStates.SingleAsync(s => s.ProbeId == id, ct);
        (state.FailStreak, state.SuccessStreak, state.FirstFailureAt, state.HealthState) = (0, 0, null, HealthState.Unknown);
        if (replaced)
        {
            // Nouvel épisode TLS : un avertissement en attente porterait sur l'ancienne cible.
            (state.TlsEpisodeFingerprint, state.TlsEpisodeStartedAt, state.TlsNotifiedAt) = (null, null, null);
            await CancelPendingAsync(n => n.ProbeId == id && n.Type == NotificationType.TlsWarning, ct);
        }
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
        var error = probe.Revision != revision ? "conflict" : await ActiveIncident(id).AnyAsync(ct) ? "incident" : null;
        if (error is not null)
            return Redirect($"/services/{probe.ServiceId}?tab=probes&error={error}");
        probe.RetiredAt = clock.GetUtcNow();
        Audit.Add(db, clock, ActorType.Admin, "probe.retire", AuditOutcome.Success, HttpContext.TraceIdentifier, targetId: id);
        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);
        return Redirect($"/services/{probe.ServiceId}?tab=probes");
    }

    /// <summary>
    /// Contrôle immédiat (REQ-P07) : mis en file pour le worker, un seul actif et un toutes les 10 s par sonde. La clé
    /// d'idempotence, propre à la page affichée, rend un double envoi sans effet.
    /// </summary>
    [HttpPost("probes/{id:guid}/check")]
    public async Task<IActionResult> Check(Guid id, Guid key, CancellationToken ct)
    {
        var serviceId = await db.Probes.Where(p => p.Id == id && p.RetiredAt == null).Select(p => (Guid?)p.ServiceId).FirstOrDefaultAsync(ct);
        if (serviceId is null || key == Guid.Empty)
            return NotFound();
        var back = $"/services/{serviceId}?tab=probes";
        if (await db.CheckRequests.AnyAsync(r => r.IdempotencyKey == key && r.ProbeId == id, ct))
            return Redirect($"{back}&check=queued");
        var now = clock.GetUtcNow();
        var since = now - CheckSpacing;
        if (await db.CheckRequests.AnyAsync(r => r.ProbeId == id && (r.State == CheckRequestState.Pending || r.State == CheckRequestState.Running), ct))
            return Redirect($"{back}&error=in-progress");
        if (await db.CheckRequests.AnyAsync(r => r.ProbeId == id && r.RequestedAt > since, ct))
            return Redirect($"{back}&error=too-soon");
        db.CheckRequests.Add(new CheckRequest { Id = Guid.CreateVersion7(), ProbeId = id, IdempotencyKey = key, RequestedAt = now });
        try
        {
            await db.SaveChangesAsync(ct);
        }
        catch (DbUpdateException e) when (e.InnerException is PostgresException { SqlState: PostgresErrorCodes.UniqueViolation })
        {
            return Redirect($"{back}&error=in-progress"); // demande concurrente ou clé d'une autre sonde : les index tranchent
        }
        return Redirect($"{back}&check=queued");
    }

    private Task<string?> ServiceNameAsync(Guid serviceId, CancellationToken ct) =>
        db.Services.Where(s => s.Id == serviceId).Select(s => s.Name).FirstOrDefaultAsync(ct);

    /// <summary>Incident ouvert ou acquitté de la sonde (au plus un, ix_incident_active), verrouillé contre le worker.</summary>
    private IQueryable<Incident> ActiveIncident(Guid probeId) => db.Incidents.FromSqlInterpolated(
        $"SELECT * FROM incident WHERE probe_id = {probeId} AND status IN ('OPEN', 'ACKNOWLEDGED') FOR UPDATE");

    private Task<int> CancelPendingAsync(System.Linq.Expressions.Expression<Func<Notification, bool>> which, CancellationToken ct) =>
        db.Notifications.Where(n => n.State == NotificationState.Pending).Where(which)
            .ExecuteUpdateAsync(u => u.SetProperty(n => n.State, NotificationState.Canceled), ct);

    private static void Apply(Probe probe, ProbeValues v)
    {
        (probe.Type, probe.Port, probe.Sni, probe.IntervalSeconds, probe.TimeoutSeconds) = (v.Type, v.Port, v.Sni, v.Interval, v.Timeout);
        (probe.ExpectedStatus, probe.FailThreshold, probe.SuccessThreshold) = (v.Expected, v.Fail, v.Success);
    }

    /// <summary>Champs du §6.1 et bornes du §7.2 ; les valeurs omises prennent les défauts de l'instance.</summary>
    private async Task<ProbeValues?> ValidateAsync(ProbeForm form, CancellationToken ct)
    {
        var settings = await db.InstanceSettings.AsNoTracking().SingleAsync(ct);
        var name = ModelState.Name(form.Name);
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
            ModelState.AddModelError(refused.Code == ProbeErrors.PortNotAllowed && !http ? nameof(form.Port) : nameof(form.Target), refused.Message);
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
        // TCP et TLS : hôte enregistré sans crochets, comme il est joint.
        return ModelState.IsValid
            ? new ProbeValues(name, type, http ? form.Target!.Trim() : address!.Host, http ? null : form.Port, sni, interval, timeout,
                (short?)expected, (short)fail, (short)success)
            : null;
    }

    private ViewResult EditView(ProbeEditPage page)
    {
        Response.StatusCode = page.Conflict || page.ConfirmationRequired ? StatusCodes.Status409Conflict : StatusCodes.Status400BadRequest;
        return View("Edit", page);
    }
}
