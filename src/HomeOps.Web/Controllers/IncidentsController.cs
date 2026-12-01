using HomeOps.Data;
using HomeOps.Data.Monitoring;
using HomeOps.Web.Auth;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace HomeOps.Web.Controllers;

/// <summary>Écran Incidents (spec §12.1, §12.4) : filtres, chronologie, acquittement et notes (REQ-I04, REQ-I05).</summary>
[Route("incidents")]
public sealed class IncidentsController(HomeOpsDbContext db, TimeProvider clock) : Controller
{
    public const int PageSize = 25;
    public const int MaxNote = 4_000;

    [HttpGet("")]
    public async Task<IActionResult> Index([FromQuery] IncidentFilter filter, CancellationToken ct) => View(await PageAsync(filter, null, ct));

    [HttpGet("{id:guid}")]
    public async Task<IActionResult> Details(Guid id, [FromQuery] IncidentFilter filter, string? error, string? notice, CancellationToken ct)
    {
        if (!await db.Incidents.AnyAsync(i => i.Id == id, ct))
            return NotFound();
        var message = error switch
        {
            "ended" => "Cet incident s'est terminé entre-temps : il ne peut plus être pris en charge. Une note reste possible.",
            _ => null,
        };
        var info = notice switch
        {
            "acknowledged" => "Incident pris en charge.",
            "already" => "Cet incident était déjà pris en charge.",
            "noted" => "Note ajoutée.",
            _ => null,
        };
        return View("Index", await PageAsync(filter, id, ct) with { Error = message, Notice = info });
    }

    /// <summary>
    /// Prise en charge d'un incident actif, tracée dans l'audit ; la répéter ne crée aucun événement, et un incident terminé
    /// entre-temps est refusé (REQ-I04, spec §8.4). Verrous dans l'ordre du worker : sonde, puis incident.
    /// </summary>
    [HttpPost("{id:guid}/acknowledge")]
    public async Task<IActionResult> Acknowledge(Guid id, [FromQuery] IncidentFilter filter, CancellationToken ct)
    {
        var probeId = await db.Incidents.Where(i => i.Id == id).Select(i => (Guid?)i.ProbeId).SingleOrDefaultAsync(ct);
        if (probeId is null)
            return NotFound();
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        await db.Database.ExecuteSqlInterpolatedAsync($"SELECT 1 FROM probe WHERE id = {probeId} FOR UPDATE", ct);
        var incident = await db.Incidents.FromSqlInterpolated($"SELECT * FROM incident WHERE id = {id} FOR UPDATE").SingleOrDefaultAsync(ct);
        if (incident is null)
            return NotFound(); // service supprimé entre-temps
        if (incident.Status == IncidentStatus.Acknowledged)
            return Redirect(filter.Link(id, "notice=already"));
        if (incident.Status != IncidentStatus.Open)
            return Redirect(filter.Link(id, "error=ended"));
        (incident.Status, incident.AcknowledgedAt) = (IncidentStatus.Acknowledged, clock.GetUtcNow());
        Audit.Add(db, clock, ActorType.Admin, "incident.acknowledge", AuditOutcome.Success, HttpContext.TraceIdentifier, targetId: id);
        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);
        return Redirect(filter.Link(id, "notice=acknowledged"));
    }

    /// <summary>Note horodatée de 1 à 4000 caractères, ajoutée quel que soit l'état ; ni édition ni suppression (REQ-I05).</summary>
    [HttpPost("{id:guid}/notes")]
    public async Task<IActionResult> Note(Guid id, string? text, [FromQuery] IncidentFilter filter, CancellationToken ct)
    {
        if (!await db.Incidents.AnyAsync(i => i.Id == id, ct))
            return NotFound();
        // Fins de ligne comptées comme le navigateur (un caractère), qui les envoie pourtant en CRLF.
        var note = text?.ReplaceLineEndings("\n").TrimEnd() ?? "";
        if (note.Trim().Length == 0 || note.Length > MaxNote)
        {
            ModelState.AddModelError("text", $"La note doit contenir de 1 à {MaxNote} caractères.");
            Response.StatusCode = StatusCodes.Status400BadRequest;
            return View("Index", await PageAsync(filter, id, ct) with { NoteText = text });
        }
        db.IncidentNotes.Add(new IncidentNote { Id = Guid.CreateVersion7(), IncidentId = id, CreatedAt = clock.GetUtcNow(), Text = note });
        await db.SaveChangesAsync(ct);
        return Redirect(filter.Link(id, "notice=noted"));
    }

    /// <summary>Liste filtrée, paginée à 25 dans un ordre stable (date d'ouverture puis identifiant), et incident choisi.</summary>
    private async Task<IncidentsPage> PageAsync(IncidentFilter filter, Guid? selectedId, CancellationToken ct)
    {
        var zone = await db.ZoneAsync(ct);
        // Début de journée locale ; un minuit sauté par le passage à l'heure d'été devient 1 h.
        DateTimeOffset Utc(DateOnly day) => TimeZoneInfo.ConvertTimeToUtc(
            zone.IsInvalidTime(day.ToDateTime(TimeOnly.MinValue)) ? day.ToDateTime(new TimeOnly(1, 0)) : day.ToDateTime(TimeOnly.MinValue), zone);
        DateTimeOffset? since = filter.From is { } from ? Utc(from) : null;
        DateTimeOffset? until = filter.To is { } to && to < DateOnly.MaxValue ? Utc(to.AddDays(1)) : null;
        var rows = from i in db.Incidents.AsNoTracking()
                   join p in db.Probes on i.ProbeId equals p.Id
                   join s in db.Services on p.ServiceId equals s.Id
                   where (filter.Service == null || s.Id == filter.Service) && (since == null || i.OpenedAt >= since) && (until == null || i.OpenedAt < until)
                   select new { Incident = i, ServiceId = s.Id, ServiceName = s.Name, ProbeName = p.Name };
        var counts = await rows.GroupBy(r => r.Incident.Status).Select(g => new { g.Key, Count = g.Count() }).ToDictionaryAsync(g => g.Key, g => g.Count, ct);
        var filtered = filter.Status switch
        {
            "active" => rows.Where(r => db.Incidents.Active().Any(i => i.Id == r.Incident.Id)),
            "resolved" => rows.Where(r => r.Incident.Status == IncidentStatus.Resolved),
            "closed" => rows.Where(r => r.Incident.Status == IncidentStatus.Closed),
            _ => rows,
        };
        var total = await filtered.CountAsync(ct);
        var page = Math.Clamp(filter.Page, 1, Math.Max(1, (total + PageSize - 1) / PageSize));
        var list = await filtered.OrderByDescending(r => r.Incident.OpenedAt).ThenByDescending(r => r.Incident.Id)
            .Skip((page - 1) * PageSize).Take(PageSize)
            .Select(r => new IncidentRow(r.Incident, r.ServiceId, r.ServiceName, r.ProbeName)).ToListAsync(ct);
        var selected = selectedId is null ? null : await db.Incidents.AsNoTracking().Where(i => i.Id == selectedId)
            .Join(db.Probes, i => i.ProbeId, p => p.Id, (i, p) => new { i, p })
            .Join(db.Services, x => x.p.ServiceId, s => s.Id, (x, s) => new IncidentRow(x.i, s.Id, s.Name, x.p.Name)).SingleAsync(ct);
        var notes = selected is null ? [] : await db.IncidentNotes.AsNoTracking().Where(n => n.IncidentId == selectedId)
            .OrderBy(n => n.CreatedAt).ThenBy(n => n.Id).ToListAsync(ct);
        var services = (await db.Services.AsNoTracking().OrderBy(s => s.NormalizedName).Select(s => new { s.Id, s.Name }).ToListAsync(ct))
            .Select(s => (s.Id, s.Name)).ToList();
        int Count(params IncidentStatus[] statuses) => statuses.Sum(s => counts.GetValueOrDefault(s));
        return new IncidentsPage(filter with { Page = page }, list, total, new Dictionary<string, int>
        {
            ["all"] = counts.Values.Sum(), ["active"] = Count(IncidentStatus.Open, IncidentStatus.Acknowledged),
            ["resolved"] = Count(IncidentStatus.Resolved), ["closed"] = Count(IncidentStatus.Closed),
        }, services, selected, notes, zone);
    }
}
