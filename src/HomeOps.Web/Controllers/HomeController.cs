using HomeOps.Data;
using HomeOps.Data.Energy;
using HomeOps.Data.Monitoring;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace HomeOps.Web.Controllers;

/// <summary>
/// Vue d'ensemble (spec §12.1) : état de chaque service, incidents actifs, fraîcheur de la collecte, mode de récupération et
/// carte énergie.
/// </summary>
[Route("")]
public sealed class HomeController(HomeOpsDbContext db, TimeProvider clock) : Controller
{
    [HttpGet("")]
    public async Task<IActionResult> Index(CancellationToken ct)
    {
        var now = clock.GetUtcNow();
        var services = await db.Services.AsNoTracking().OrderBy(s => s.NormalizedName).ToListAsync(ct);
        var incidents = await (
            from i in db.Incidents.AsNoTracking().Active()
            join p in db.Probes on i.ProbeId equals p.Id
            join s in db.Services on p.ServiceId equals s.Id
            orderby i.OpenedAt descending, i.Id descending
            select new IncidentRow(i, s.Id, s.Name, p.Name)).ToListAsync(ct);
        var energy = await db.SummaryAsync(null, now, ct);
        var today = energy is null ? null : (await db.DaysAsync(energy.Source.Id, 1, now, ct)).Total;
        return View(new DashboardPage(services, await db.StatusesAsync([.. services.Select(s => s.Id)], now, ct), incidents,
            await db.IsAliveAsync(now, ct), await db.IsFailingAsync(now, ct), now, await db.ZoneAsync(ct), await db.RecoverySinceAsync(ct),
            energy, today));
    }
}
