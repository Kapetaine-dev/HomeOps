using HomeOps.Data;
using HomeOps.Web.Auth;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace HomeOps.Web.Controllers;

[Route("settings")]
public sealed class SettingsController(HomeOpsDbContext db, TimeProvider clock) : Controller
{
    /// <summary>
    /// Choix global du thème, réservé à l'admin connecté (spec §12.5, REQ-U08) et appliqué aussi au kiosque.
    /// Changement et audit dans le même enregistrement, contrôlé par xmin.
    /// </summary>
    [HttpPost("theme")]
    public async Task<IActionResult> Theme(Theme? theme, string? returnUrl, CancellationToken ct)
    {
        if (theme is not { } chosen || !Enum.IsDefined(chosen))
            return BadRequest();
        var settings = await db.InstanceSettings.SingleAsync(ct);
        if (settings.ThemeDefault != chosen)
        {
            settings.ThemeDefault = chosen;
            Audit.Add(db, clock, ActorType.Admin, "settings.theme", AuditOutcome.Success, HttpContext.TraceIdentifier);
            await db.SaveChangesAsync(ct);
        }
        return LocalRedirect(Url.IsLocalUrl(returnUrl) ? returnUrl : "/");
    }
}
