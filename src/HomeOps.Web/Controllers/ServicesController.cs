using HomeOps.Data;
using HomeOps.Data.Docker;
using HomeOps.Data.Monitoring;
using HomeOps.Web.Auth;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Npgsql;

namespace HomeOps.Web.Controllers;

/// <summary>Inventaire des services (spec §6, REQ-S01 à REQ-S08).</summary>
[Route("services")]
public sealed partial class ServicesController(HomeOpsDbContext db, TimeProvider clock) : Controller
{
    public const int MaxServices = 20;

    /// <summary>Durées de maintenance proposées, dans les bornes de 5 minutes à 7 jours (spec §8.2).</summary>
    public static readonly (int Minutes, string Label)[] MaintenanceDurations =
    [
        (5, "5 minutes"), (15, "15 minutes"), (30, "30 minutes"), (60, "1 heure"), (120, "2 heures"), (240, "4 heures"), (480, "8 heures"),
        (720, "12 heures"), (1_440, "1 jour"), (2_880, "2 jours"), (4_320, "3 jours"), (10_080, "7 jours"),
    ];

    [HttpGet("")]
    public async Task<IActionResult> Index(string? q, CancellationToken ct) => View(await PageAsync(q, null, "overview", ct));

    [HttpGet("{id:guid}")]
    public async Task<IActionResult> Details(Guid id, string? tab, string? q, string? error, string? check, string? docker, string? confirm,
        CancellationToken ct)
    {
        var service = await db.Services.AsNoTracking().FirstOrDefaultAsync(s => s.Id == id, ct);
        if (service is null)
            return NotFound();
        var message = error switch
        {
            "incident" => "Retrait impossible : un incident est actif sur cette sonde.",
            "conflict" => "Cette sonde a été modifiée entre-temps : vérifiez-la avant de la retirer.",
            "in-progress" => "Un contrôle de cette sonde est déjà en attente ou en cours.",
            "too-soon" => "Un seul contrôle immédiat par sonde toutes les 10 secondes : réessayez dans un instant.",
            "mode-conflict" => "Le mode de ce service a changé entre-temps : vérifiez-le avant de recommencer.",
            "duration" => "La maintenance dure de 5 minutes à 7 jours.",
            "reason" => "Le motif de maintenance fait 500 caractères au plus.",
            _ => null,
        };
        var notice = docker switch
        {
            "associated" => "Conteneur associé : son état est relevé toutes les 30 secondes.",
            "unchanged" => "Ce conteneur est déjà associé à ce service.",
            "queued" => "Commande enregistrée : le worker l'envoie au connecteur ; son suivi s'affiche ci-dessous.",
            _ => check != "queued" ? null
                : "Contrôle demandé : rechargez la page dans quelques secondes pour voir son résultat."
                  + (service.Mode == ServiceMode.Suspended ? " Service suspendu : ce contrôle est enregistré sans effet sur les incidents." : ""),
        };
        var page = await PageAsync(q, service, tab == "probes" ? "probes" : "overview", ct) with { Error = message, Notice = notice };
        return View("Index", Enum.TryParse<InterventionAction>(confirm, ignoreCase: true, out var action) && Enum.IsDefined(action)
            ? WithConfirm(page, action) : page);
    }

    [HttpGet("new")]
    public IActionResult New() => View("Edit", new ServiceEditPage(null, new ServiceForm()));

    [HttpPost("")]
    public async Task<IActionResult> Create(ServiceForm form, CancellationToken ct)
    {
        var values = Validate(form);
        if (!ModelState.IsValid)
            return EditView(null, form);
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        // Limite de 20 services, tenue en transaction : les créations concurrentes sont sérialisées (REQ-S01).
        await db.Database.ExecuteSqlRawAsync("SELECT 1 FROM instance_settings WHERE id = 1 FOR UPDATE", ct);
        if (await db.Services.CountAsync(ct) >= MaxServices)
        {
            ModelState.AddModelError(string.Empty, $"Limite atteinte : {MaxServices} services au plus.");
            return EditView(null, form);
        }
        var service = new Service
        {
            Id = Guid.CreateVersion7(), Name = values.Name, NormalizedName = values.Normalized, Address = values.Address,
            Description = values.Description, TroubleshootingNotes = values.Notes,
        };
        db.Services.Add(service);
        Audit.Add(db, clock, ActorType.Admin, "service.create", AuditOutcome.Success, HttpContext.TraceIdentifier, targetId: service.Id);
        if (!await SaveAsync(ct))
            return EditView(null, form);
        await tx.CommitAsync(ct);
        return Redirect($"/services/{service.Id}");
    }

    [HttpGet("{id:guid}/edit")]
    public async Task<IActionResult> Edit(Guid id, CancellationToken ct)
    {
        var s = await db.Services.AsNoTracking().FirstOrDefaultAsync(s => s.Id == id, ct);
        return s is null
            ? NotFound()
            : View(new ServiceEditPage(id, new ServiceForm
            {
                Name = s.Name, Address = s.Address, Description = s.Description, Notes = s.TroubleshootingNotes, Version = s.Version,
            }));
    }

    [HttpPost("{id:guid}")]
    public async Task<IActionResult> Update(Guid id, ServiceForm form, CancellationToken ct)
    {
        var values = Validate(form);
        var service = await db.Services.FirstOrDefaultAsync(s => s.Id == id, ct);
        if (service is null)
            return NotFound();
        if (!ModelState.IsValid)
            return EditView(id, form);
        // Concurrence optimiste sur xmin : une modification intermédiaire n'est jamais écrasée (REQ-S08).
        db.Entry(service).Property(s => s.Version).OriginalValue = form.Version;
        (service.Name, service.NormalizedName, service.Address) = (values.Name, values.Normalized, values.Address);
        (service.Description, service.TroubleshootingNotes) = (values.Description, values.Notes);
        Audit.Add(db, clock, ActorType.Admin, "service.update", AuditOutcome.Success, HttpContext.TraceIdentifier, targetId: id);
        try
        {
            if (!await SaveAsync(ct))
                return EditView(id, form);
        }
        catch (DbUpdateConcurrencyException)
        {
            return EditView(id, form, conflict: true);
        }
        return Redirect($"/services/{id}");
    }

    [HttpGet("{id:guid}/delete")]
    public async Task<IActionResult> ConfirmDelete(Guid id, CancellationToken ct)
    {
        var service = await db.Services.AsNoTracking().FirstOrDefaultAsync(s => s.Id == id, ct);
        return service is null ? NotFound() : View("Delete", service);
    }

    /// <summary>Suppression confirmée par le nom, en cascade, refusée si une intervention Docker bloque (REQ-S06, REQ-S07).</summary>
    [HttpPost("{id:guid}/delete")]
    public async Task<IActionResult> Delete(Guid id, string? confirmationName, uint version, CancellationToken ct)
    {
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        var service = await db.Services.FirstOrDefaultAsync(s => s.Id == id, ct);
        if (service is null)
            return NotFound();
        if (confirmationName?.Trim().ToUpperInvariant() != service.NormalizedName)
        {
            ModelState.AddModelError(nameof(confirmationName), "Saisissez exactement le nom du service.");
            return View("Delete", service);
        }
        // Même ordre que l'association d'un conteneur : ligne du service, puis ses liaisons.
        await db.Database.ExecuteSqlInterpolatedAsync($"SELECT 1 FROM service WHERE id = {id} FOR UPDATE", ct);
        await db.Database.ExecuteSqlInterpolatedAsync($"SELECT 1 FROM docker_association WHERE service_id = {id} FOR UPDATE", ct);
        if (await db.Interventions.Blocking().AnyAsync(i => db.DockerAssociations.Any(a => a.Id == i.AssociationId && a.ServiceId == id), ct))
        {
            ModelState.AddModelError(string.Empty, "Suppression impossible : une opération Docker est en cours ou indéterminée.");
            Response.StatusCode = StatusCodes.Status409Conflict;
            return View("Delete", service);
        }
        db.Entry(service).Property(s => s.Version).OriginalValue = version;
        db.Services.Remove(service);
        Audit.Add(db, clock, ActorType.Admin, "service.delete", AuditOutcome.Success, HttpContext.TraceIdentifier, targetId: id);
        try
        {
            await db.SaveChangesAsync(ct);
        }
        catch (DbUpdateConcurrencyException)
        {
            // Modifié entre-temps : nouvelle confirmation ; supprimé entre-temps : plus rien à faire.
            if (await db.Services.AsNoTracking().FirstOrDefaultAsync(s => s.Id == id, ct) is not { } current)
                return Redirect("/services");
            ModelState.AddModelError(string.Empty, "Ce service a été modifié entre-temps : vérifiez-le avant de le supprimer.");
            Response.StatusCode = StatusCodes.Status409Conflict;
            return View("Delete", current);
        }
        await tx.CommitAsync(ct);
        return Redirect("/services");
    }

    /// <summary>
    /// Change le mode de surveillance (spec §8.2) ; la révision de mode affichée protège d'un changement concurrent. Passer de
    /// la maintenance à la suspension la termine ; de la suspension à la maintenance, les contrôles reprennent en maintenance.
    /// </summary>
    [HttpPost("{id:guid}/mode")]
    public async Task<IActionResult> Mode(Guid id, string? mode, int modeRevision, int? durationMinutes, string? reason, CancellationToken ct)
    {
        if (!Enum.TryParse<ServiceMode>(mode, out var target) || !Enum.IsDefined(target))
            return BadRequest();
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        var service = await db.LockServiceAsync(id, ct);
        if (service is null)
            return NotFound();
        var back = $"/services/{id}";
        if (service.ModeRevision != modeRevision || service.Mode == target)
            return Redirect($"{back}?error=mode-conflict");
        var now = clock.GetUtcNow();
        reason = string.IsNullOrWhiteSpace(reason) ? null : reason.Trim();
        DateTimeOffset? endsAt = null;
        if (target == ServiceMode.Maintenance)
        {
            var duration = TimeSpan.FromMinutes(durationMinutes ?? 0);
            if (duration < ServiceModes.MinMaintenance || duration > ServiceModes.MaxMaintenance)
                return Redirect($"{back}?error=duration");
            if (reason?.Length > 500)
                return Redirect($"{back}?error=reason");
            endsAt = now + duration;
        }
        await db.ChangeAsync(service, target, now, ct, endsAt, reason);
        Audit.Add(db, clock, ActorType.Admin, "service.mode", AuditOutcome.Success, HttpContext.TraceIdentifier, targetId: id);
        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);
        return Redirect(back);
    }

    private async Task<ServicesPage> PageAsync(string? q, Service? selected, string tab, CancellationToken ct)
    {
        var query = db.Services.AsNoTracking();
        var total = await query.CountAsync(ct);
        if (!string.IsNullOrWhiteSpace(q))
            query = query.Where(s => s.NormalizedName.Contains(q.Trim().ToUpperInvariant()));
        var services = await query.OrderBy(s => s.NormalizedName).ToListAsync(ct);
        var probes = selected is null
            ? []
            : await db.Probes.AsNoTracking().Where(p => p.ServiceId == selected.Id && p.RetiredAt == null).OrderBy(p => p.Name).ToListAsync(ct);
        // Dernier résultat de la révision courante : une configuration modifiée reste sans résultat jusqu'à sa première observation.
        var last = new Dictionary<Guid, ProbeResult>();
        foreach (var probe in tab == "probes" ? probes : [])
            if (await db.ProbeResults.AsNoTracking().Where(r => r.ProbeId == probe.Id && r.ProbeRevision == probe.Revision)
                    .OrderByDescending(r => r.ObservedAt).FirstOrDefaultAsync(ct) is { } result)
                last[probe.Id] = result;
        var now = clock.GetUtcNow();
        var ids = services.Select(s => s.Id).ToHashSet();
        if (selected is not null)
            ids.Add(selected.Id);
        var statuses = await db.StatusesAsync(ids, now, ct);
        var maintenance = selected is null ? null
            : await db.Maintenances.AsNoTracking().SingleOrDefaultAsync(m => m.ServiceId == selected.Id && m.EndedAt == null, ct);
        var association = selected is null ? null
            : await db.DockerAssociations.AsNoTracking().SingleOrDefaultAsync(a => a.ServiceId == selected.Id && a.InactiveAt == null, ct);
        return new ServicesPage(q, total, services, statuses, selected, maintenance, probes, tab, now, await db.ZoneAsync(ct), last)
        {
            Association = association,
            Beats = await db.PulsesAsync(ids, now, ct),
            LastIntervention = association is null ? null
                : await db.Interventions.AsNoTracking().Where(i => i.AssociationId == association.Id)
                    .OrderByDescending(i => i.RequestedAt).FirstOrDefaultAsync(ct),
            Blocked = association is not null && await db.Interventions.Blocking()
                .AnyAsync(i => i.ConnectorId == association.ConnectorId && i.ContainerId == association.ContainerId, ct),
            Recovery = await db.RecoverySinceAsync(ct),
        };
    }

    private (string Name, string Normalized, string Address, string? Description, string? Notes) Validate(ServiceForm form)
    {
        var name = ModelState.Name(form.Name);
        var address = form.Address?.Trim() ?? "";
        if (address.Length is < 1 or > 2048)
            ModelState.AddModelError(nameof(form.Address), "L'adresse doit contenir de 1 à 2048 caractères.");
        else if (!IsDescriptiveAddress(address))
            ModelState.AddModelError(nameof(form.Address), "Indiquez une URL http(s) sans identifiants, un nom d'hôte ou une adresse IP.");
        var description = string.IsNullOrWhiteSpace(form.Description) ? null : form.Description.Trim();
        if (description?.Length > 500)
            ModelState.AddModelError(nameof(form.Description), "La description fait 500 caractères au plus.");
        var notes = string.IsNullOrWhiteSpace(form.Notes) ? null : form.Notes.TrimEnd();
        if (notes?.Length > 10_000)
            ModelState.AddModelError(nameof(form.Notes), "Les notes font 10 000 caractères au plus.");
        return (name, name.ToUpperInvariant(), address, description, notes);
    }

    /// <summary>Adresse descriptive (REQ-S02) : informative, jamais une commande ni la cible implicite des sondes.</summary>
    private static bool IsDescriptiveAddress(string address) => address.Contains("://")
        ? Uri.TryCreate(address, UriKind.Absolute, out var uri) && uri.Scheme is "http" or "https" && uri.UserInfo.Length == 0
        : Uri.CheckHostName(address) is UriHostNameType.Dns or UriHostNameType.IPv4 or UriHostNameType.IPv6;

    /// <summary>Enregistre ; un nom déjà pris (index unique, insensible à la casse) devient une erreur de champ (REQ-S02).</summary>
    private async Task<bool> SaveAsync(CancellationToken ct)
    {
        try
        {
            await db.SaveChangesAsync(ct);
            return true;
        }
        catch (DbUpdateException e) when (e.InnerException is PostgresException { SqlState: PostgresErrorCodes.UniqueViolation })
        {
            ModelState.AddModelError(nameof(ServiceForm.Name), "Un service porte déjà ce nom.");
            return false;
        }
    }

    private ViewResult EditView(Guid? id, ServiceForm form, bool conflict = false)
    {
        Response.StatusCode = conflict ? StatusCodes.Status409Conflict : StatusCodes.Status400BadRequest;
        return View("Edit", new ServiceEditPage(id, form, conflict));
    }
}
