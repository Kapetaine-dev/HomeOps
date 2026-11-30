using HomeOps.Data;
using HomeOps.Web.Auth;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace HomeOps.Web.Controllers;

/// <summary>ACC-02, ACC-03, ACC-05 : compte, changement de mot de passe et déconnexion (REQ-A06, REQ-A07).</summary>
[Route("profile")]
public sealed class ProfileController(HomeOpsDbContext db, Sessions sessions, PasswordPolicy policy,
    IPasswordHasher<AdminAccount> hasher, TimeProvider clock) : Controller
{
    [HttpGet("")]
    public async Task<IActionResult> Index(CancellationToken ct) => View(await PageAsync(new PasswordForm(), ct));

    [HttpPost("password")]
    public async Task<IActionResult> ChangePassword(PasswordForm form, CancellationToken ct)
    {
        var admin = await db.AdminAccounts.SingleAsync(ct);
        if (hasher.VerifyHashedPassword(admin, admin.PasswordHash, form.CurrentPassword ?? "") == PasswordVerificationResult.Failed)
            ModelState.AddModelError(nameof(form.CurrentPassword), "Le mot de passe actuel est incorrect.");
        else if (policy.Validate(form.NewPassword, admin.Login) is { } error)
            ModelState.AddModelError(nameof(form.NewPassword), error);
        else if (form.NewPassword != form.Confirmation)
            ModelState.AddModelError(nameof(form.Confirmation), "La confirmation ne correspond pas au nouveau mot de passe.");
        if (!ModelState.IsValid)
        {
            Response.StatusCode = StatusCodes.Status400BadRequest;
            return View("Index", await PageAsync(new PasswordForm(), ct));
        }

        admin.PasswordHash = hasher.HashPassword(admin, form.NewPassword!);
        Audit.Add(db, clock, ActorType.Admin, "account.password", AuditOutcome.Success, HttpContext.TraceIdentifier);
        await db.SaveChangesAsync(ct);
        await sessions.RevokeAdminSessionsAsync(ct);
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

    private async Task<ProfilePage> PageAsync(PasswordForm form, CancellationToken ct)
    {
        var admin = await db.AdminAccounts.AsNoTracking().SingleAsync(ct);
        var zone = TimeZoneInfo.FindSystemTimeZoneById(await db.InstanceSettings.Select(s => s.Timezone).SingleAsync(ct));
        var started = DateTimeOffset.Parse(User.FindFirst(SessionHandler.StartedClaim)!.Value);
        string Local(DateTimeOffset value) => TimeZoneInfo.ConvertTime(value, zone).ToString("dd/MM/yyyy HH:mm");
        return new ProfilePage(admin.Login, admin.LastSuccessfulLoginAt is { } last ? Local(last) : null, Local(started), form);
    }
}
