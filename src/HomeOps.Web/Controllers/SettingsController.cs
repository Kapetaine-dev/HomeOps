using HomeOps.Data;
using HomeOps.Web.Auth;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace HomeOps.Web.Controllers;

[Route("settings")]
public sealed class SettingsController(HomeOpsDbContext db, TimeProvider clock) : Controller
{
    /// <summary>Choix global du thème, réservé à l'admin connecté (spec §12.5, REQ-U08) ; appliqué aussi au kiosque.</summary>
    [HttpPost("theme")]
    public async Task<IActionResult> Theme(Theme theme, string? returnUrl, CancellationToken ct)
    {
        if (!ModelState.IsValid || !Enum.IsDefined(theme))
            return BadRequest();
        await db.InstanceSettings.ExecuteUpdateAsync(u => u.SetProperty(s => s.ThemeDefault, theme), ct);
        Audit.Add(db, clock, ActorType.Admin, "settings.theme", AuditOutcome.Success, HttpContext.TraceIdentifier);
        await db.SaveChangesAsync(ct);
        return LocalRedirect(Url.IsLocalUrl(returnUrl) ? returnUrl : "/");
    }
}
