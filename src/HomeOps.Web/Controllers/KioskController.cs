using HomeOps.Data;
using HomeOps.Data.Monitoring;
using HomeOps.Web.Auth;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;

namespace HomeOps.Web.Controllers;

/// <summary>
/// ACC-06, CON-04 : session kiosque distincte, en lecture seule, activée par un secret dédié (REQ-A08, REQ-A09) ; synthèse
/// réduite calculée côté serveur, jamais la synthèse administrateur filtrée dans le navigateur (REQ-U06, §14.1).
/// </summary>
[Route("kiosk")]
[Authorize(Policy = Schemes.Kiosk)]
public sealed class KioskController(HomeOpsDbContext db, Sessions sessions, Secrets secrets, TimeProvider clock) : Controller
{
    [HttpGet("activate")]
    [AllowAnonymous]
    public IActionResult Activate() => View(new KioskForm());

    [HttpPost("activate")]
    [AllowAnonymous]
    [EnableRateLimiting(RateLimits.Auth)]
    public async Task<IActionResult> Activate(KioskForm form, CancellationToken ct)
    {
        var granted = secrets.MatchesKiosk(form.KioskSecret);
        Audit.Add(db, clock, ActorType.Anonymous, "kiosk.activate", granted ? AuditOutcome.Success : AuditOutcome.Denied,
            HttpContext.TraceIdentifier);
        await db.SaveChangesAsync(ct);
        if (!granted)
        {
            ModelState.AddModelError(nameof(form.KioskSecret), "Secret kiosque incorrect.");
            Response.StatusCode = StatusCodes.Status400BadRequest;
            return View(new KioskForm());
        }
        await sessions.StartAsync(HttpContext, PrincipalType.Kiosk, LoginGuard.ToMicroseconds(clock.GetUtcNow()), ct);
        return Redirect("/kiosk");
    }

    [HttpGet("")]
    public async Task<IActionResult> Index(CancellationToken ct) => View(await DashboardPage.LoadAsync(db, clock.GetUtcNow(), ct));

    /// <summary>Synthèse seule, pour l'actualisation automatique, jamais mise en cache.</summary>
    [HttpGet("summary")]
    [BackgroundRefresh]
    public async Task<IActionResult> Summary(CancellationToken ct)
    {
        Response.Headers.CacheControl = "no-store";
        return PartialView("_Summary", await DashboardPage.LoadAsync(db, clock.GetUtcNow(), ct));
    }

    /// <summary>
    /// Même synthèse en JSON (§14.1) : noms, mode, disponibilité, incidents, avertissements et énergie ; ni identifiant, ni
    /// description, notes, adresse, sonde, détail Docker ou identité de la prise. Dates UTC en Z, réponse jamais mise en cache.
    /// </summary>
    [HttpGet("/api/kiosk")]
    [BackgroundRefresh]
    public async Task<IActionResult> Snapshot(CancellationToken ct)
    {
        Response.Headers.CacheControl = "no-store";
        var page = await DashboardPage.LoadAsync(db, clock.GetUtcNow(), ct, beats: false);
        var (energy, today) = (page.Energy, page.EnergyToday);
        return Json(new
        {
            generatedAt = page.Now.UtcDateTime,
            warnings = new { collectionStopped = !page.WorkerAlive, mailFailing = page.MailFailing, recovery = page.Recovery is not null },
            activeIncidents = page.ActiveIncidents.Count,
            services = page.Services.Select(s =>
            {
                var status = page.Statuses[s.Id];
                return new
                {
                    name = s.Name, mode = EnumNames<ServiceMode>.Write(s.Mode), availability = EnumNames<Availability>.Write(status.Availability),
                    reason = status.Reason, observedAt = status.ObservedAt?.UtcDateTime,
                    certificateExpiresAt = status.CertificateExpiresAt?.UtcDateTime,
                };
            }),
            energy = energy is null ? null : new
            {
                simulated = energy.Simulated, enabled = energy.Source.Enabled, stale = energy.Stale, powerW = energy.CurrentW,
                observedAt = energy.Now.ObservedAt?.UtcDateTime, todayKwh = today!.Kwh, todayComplete = today.Complete,
                tariffEurPerKwh = energy.TariffEurPerKwh, costEur = energy.Cost(today.Kwh),
            },
        });
    }
}
