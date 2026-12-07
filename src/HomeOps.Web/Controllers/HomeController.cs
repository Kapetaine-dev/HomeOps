using HomeOps.Data;
using HomeOps.Web.Auth;
using Microsoft.AspNetCore.Mvc;

namespace HomeOps.Web.Controllers;

/// <summary>
/// Vue d'ensemble (spec §12.1) : état de chaque service, incidents actifs, fraîcheur de la collecte, mode de récupération et
/// carte énergie ; actualisée par un seul appel groupé (REQ-ECO02).
/// </summary>
[Route("")]
public sealed class HomeController(HomeOpsDbContext db, TimeProvider clock) : Controller
{
    [HttpGet("")]
    public async Task<IActionResult> Index(CancellationToken ct) => View(await DashboardPage.LoadAsync(db, clock.GetUtcNow(), ct));

    /// <summary>Synthèse seule, rendue par le serveur pour l'actualisation automatique, jamais mise en cache.</summary>
    [HttpGet("summary")]
    [BackgroundRefresh]
    public async Task<IActionResult> Summary(CancellationToken ct)
    {
        Response.Headers.CacheControl = "no-store";
        return PartialView("_Summary", await DashboardPage.LoadAsync(db, clock.GetUtcNow(), ct));
    }
}
