using HomeOps.Data;
using HomeOps.Web.Auth;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.EntityFrameworkCore;

namespace HomeOps.Web.Controllers;

/// <summary>ACC-01 : message générique, verrouillage après 5 échecs, débit limité par IP (REQ-A03, REQ-A04).</summary>
[AllowAnonymous]
[Route("auth")]
public sealed class AuthController(HomeOpsDbContext db, Sessions sessions, LoginGuard guard,
    IPasswordHasher<AdminAccount> hasher, TimeProvider clock) : Controller
{
    public const string Failure = "Identifiant ou mot de passe incorrect, ou connexion temporairement bloquée.";

    private static readonly AdminAccount Decoy = new() { Login = "", NormalizedLogin = "", PasswordHash = "" };
    private static readonly string DecoyHash = new PasswordHasher<AdminAccount>().HashPassword(Decoy, Guid.NewGuid().ToString());

    [HttpGet("login")]
    public IActionResult Login(string? returnUrl) => View(new LoginForm { ReturnUrl = returnUrl });

    [HttpPost("login")]
    [EnableRateLimiting(RateLimits.Auth)]
    public async Task<IActionResult> Login(LoginForm form, CancellationToken ct)
    {
        var now = LoginGuard.ToMicroseconds(clock.GetUtcNow());
        var admin = await db.AdminAccounts.AsNoTracking().SingleOrDefaultAsync(ct);
        if (admin is null || admin.NormalizedLogin != Logins.Normalize(form.Login))
        {
            hasher.VerifyHashedPassword(Decoy, DecoyHash, form.Password ?? "");
            return await RefuseAsync(form, "auth.login", AuditOutcome.Failure, ct);
        }

        var result = hasher.VerifyHashedPassword(admin, admin.PasswordHash, form.Password ?? "");
        if (admin.LockoutUntil > now)
            return await RefuseAsync(form, "auth.login", AuditOutcome.Denied, ct);
        if (result == PasswordVerificationResult.Failed)
            return await guard.RecordFailureAsync(ct)
                ? await RefuseAsync(form, "auth.lockout", AuditOutcome.Denied, ct)
                : await RefuseAsync(form, "auth.login", AuditOutcome.Failure, ct);

        var hash = result == PasswordVerificationResult.SuccessRehashNeeded ? hasher.HashPassword(admin, form.Password!) : admin.PasswordHash;
        if (!await guard.TrySucceedAsync(now, hash, ct))
            return await RefuseAsync(form, "auth.login", AuditOutcome.Denied, ct);

        Audit.Add(db, clock, ActorType.Admin, "auth.login", AuditOutcome.Success, HttpContext.TraceIdentifier, now);
        await db.SaveChangesAsync(ct);
        await sessions.StartAsync(HttpContext, PrincipalType.Admin, now, ct);
        return LocalRedirect(Url.IsLocalUrl(form.ReturnUrl) ? form.ReturnUrl : "/");
    }

    private async Task<IActionResult> RefuseAsync(LoginForm form, string action, AuditOutcome outcome, CancellationToken ct)
    {
        Audit.Add(db, clock, ActorType.Anonymous, action, outcome, HttpContext.TraceIdentifier);
        await db.SaveChangesAsync(ct);
        ModelState.AddModelError("", Failure);
        Response.StatusCode = StatusCodes.Status400BadRequest;
        return View(new LoginForm { Login = form.Login, ReturnUrl = form.ReturnUrl });
    }
}
