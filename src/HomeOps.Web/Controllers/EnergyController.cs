using HomeOps.Data;
using Microsoft.AspNetCore.Mvc;

namespace HomeOps.Web.Controllers;

/// <summary>
/// Consultation de l'énergie (ENE-02, spec §12.4, §13.2) : lecture seule, aucune route ne commande la prise (REQ-E10).
/// </summary>
public sealed class EnergyController(HomeOpsDbContext db, TimeProvider clock) : Controller
{
    /// <summary>Détail : période inconnue ramenée à 24 h, source inconnue introuvable.</summary>
    [HttpGet("/energy")]
    public async Task<IActionResult> Index(string? period, Guid? source, CancellationToken ct)
    {
        if (!ModelState.IsValid)
            return NotFound();
        var page = await db.PageAsync(EnergyRange.Parse(period) ?? EnergyRange.Day, source, clock.GetUtcNow(), ct);
        return page is null ? NotFound() : View(page);
    }

    /// <summary>Puissance, énergie, coût et qualité ; 289 points de courbe ou 30 jours au plus (DEC10, REQ-ECO03).</summary>
    [HttpGet("/api/energy")]
    public async Task<IActionResult> Snapshot(string? period, Guid? sourceId, CancellationToken ct)
    {
        if (!ModelState.IsValid || EnergyRange.Parse(period) is not { } range)
            return BadRequest();
        if (await db.PageAsync(range, sourceId, clock.GetUtcNow(), ct) is not { } page)
            return NotFound();
        if (page.Summary is not { } summary)
            return Json(new { generatedAt = page.Now, period = range.Key, source = (object?)null });
        var (source, total) = (summary.Source, page.Total!);
        return Json(new
        {
            generatedAt = page.Now,
            period = range.Key,
            source = new
            {
                id = source.Id, deviceIdentity = source.DeviceIdentity, kind = EnumNames<EnergySourceKind>.Write(source.Kind),
                simulated = summary.Simulated, enabled = source.Enabled,
            },
            now = new { powerW = summary.Now.PowerW, observedAt = summary.Now.ObservedAt, stale = summary.Now.IsStale },
            tariffEurPerKwh = summary.TariffEurPerKwh,
            energy = new
            {
                kwh = total.Kwh, estimatedKwh = total.EstimatedKwh, hasEstimate = total.HasEstimate, complete = total.Complete,
                costEur = summary.Cost(total.Kwh),
            },
            power = page.Hours is { } hours
                ? new { coverage = hours.PowerCoverage, points = hours.Curve.Select(p => new { at = p.At, powerW = p.PowerW }) }
                : null,
            days = page.Days?.Days.Select(d => new
            {
                date = d.Date, kwh = d.Energy.Kwh, estimatedKwh = d.Energy.EstimatedKwh, hasEstimate = d.Energy.HasEstimate,
                complete = d.Energy.Complete, inProgress = d.InProgress, costEur = summary.Cost(d.Energy.Kwh),
            }),
        });
    }
}
