using HomeOps.Data;
using HomeOps.Web.Auth;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;

namespace HomeOps.Web.Controllers;

/// <summary>ACC-06, CON-04 : session kiosque distincte, en lecture seule, activée par un secret dédié (REQ-A08, REQ-A09).</summary>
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
    public IActionResult Index() => View();

    [HttpGet("/api/kiosk")]
    public IActionResult Snapshot() => Json(new { generatedAt = clock.GetUtcNow(), services = Array.Empty<object>() });
}
