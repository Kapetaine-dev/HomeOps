using HomeOps.Data;
using HomeOps.Web.Auth;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.EntityFrameworkCore;

namespace HomeOps.Web.Controllers;

/// <summary>ACC-02, ACC-03, ACC-05 : compte, changement de mot de passe et déconnexion (REQ-A06, REQ-A07).</summary>
[Route("profile")]
public sealed class ProfileController(HomeOpsDbContext db, Sessions sessions, LoginGuard guard, PasswordPolicy policy,
    IPasswordHasher<AdminAccount> hasher, TimeProvider clock) : Controller
{
    [HttpGet("")]
    public async Task<IActionResult> Index(CancellationToken ct) => View(await PageAsync(ct));

    [HttpPost("password")]
    [EnableRateLimiting(RateLimits.Auth)]
    public async Task<IActionResult> ChangePassword(PasswordForm form, CancellationToken ct)
    {
        var admin = await db.AdminAccounts.SingleAsync(ct);
        if (await guard.IsLockedAsync(ct))
            ModelState.AddModelError(nameof(form.CurrentPassword), "Trop de tentatives : réessayez dans quelques minutes.");
        else if (hasher.VerifyHashedPassword(admin, admin.PasswordHash, form.CurrentPassword ?? "") == PasswordVerificationResult.Failed)
        {
            await guard.RecordFailureAsync(ct);
            ModelState.AddModelError(nameof(form.CurrentPassword), "Le mot de passe actuel est incorrect.");
        }
        else if (policy.Validate(form.NewPassword, admin.Login) is { } error)
            ModelState.AddModelError(nameof(form.NewPassword), error);
        else if (form.NewPassword != form.Confirmation)
            ModelState.AddModelError(nameof(form.Confirmation), "La confirmation ne correspond pas au nouveau mot de passe.");
        if (!ModelState.IsValid)
        {
            Response.StatusCode = StatusCodes.Status400BadRequest;
            return View("Index", await PageAsync(ct));
        }

        await using (var transaction = await db.Database.BeginTransactionAsync(ct))
        {
            admin.PasswordHash = hasher.HashPassword(admin, form.NewPassword!);
            Audit.Add(db, clock, ActorType.Admin, "account.password", AuditOutcome.Success, HttpContext.TraceIdentifier);
            await db.SaveChangesAsync(ct);
            await sessions.RevokeAdminSessionsAsync(ct);
            await transaction.CommitAsync(ct);
        }
        await sessions.EndAsync(HttpContext, PrincipalType.Admin, ct);
        return Redirect("/auth/login?changed=1");
    }

    [HttpPost("/auth/logout")]
    public async Task<IActionResult> Logout(CancellationToken ct)
    {
        await sessions.EndAsync(HttpContext, PrincipalType.Admin, ct);
        Audit.Add(db, clock, ActorType.Admin, "auth.logout", AuditOutcome.Success, HttpContext.TraceIdentifier);
        await db.SaveChangesAsync(ct);
        return Redirect("/auth/login");
    }

    /// <summary>« Dernière connexion réussie » : la précédente connexion, hors celle qui a ouvert cette session.</summary>
    private async Task<ProfilePage> PageAsync(CancellationToken ct)
    {
        var login = await db.AdminAccounts.Select(a => a.Login).SingleAsync(ct);
        var zone = TimeZoneInfo.FindSystemTimeZoneById(await db.InstanceSettings.Select(s => s.Timezone).SingleAsync(ct));
        var started = DateTimeOffset.Parse(User.FindFirst(SessionHandler.StartedClaim)!.Value);
        var previous = await db.AuditEvents
            .Where(e => e.Action == "auth.login" && e.Outcome == AuditOutcome.Success && e.OccurredAt != started)
            .MaxAsync(e => (DateTimeOffset?)e.OccurredAt, ct);
        string Local(DateTimeOffset value) => TimeZoneInfo.ConvertTime(value, zone).ToString("dd/MM/yyyy HH:mm");
        return new ProfilePage(login, previous is { } last ? Local(last) : null, Local(started));
    }
}
