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
public sealed class AuthController(HomeOpsDbContext db, Sessions sessions, IPasswordHasher<AdminAccount> hasher, TimeProvider clock)
    : Controller
{
    public const string Failure = "Identifiant ou mot de passe incorrect, ou connexion temporairement bloquée.";
    private const int MaxFailures = 5;
    private static readonly TimeSpan Lockout = TimeSpan.FromMinutes(15);

    private static readonly AdminAccount Decoy = new() { Login = "", NormalizedLogin = "", PasswordHash = "" };
    private static readonly string DecoyHash = new PasswordHasher<AdminAccount>().HashPassword(Decoy, Guid.NewGuid().ToString());

    [HttpGet("login")]
    public IActionResult Login(string? returnUrl) => View(new LoginForm { ReturnUrl = returnUrl });

    [HttpPost("login")]
    [EnableRateLimiting(RateLimits.Auth)]
    public async Task<IActionResult> Login(LoginForm form, CancellationToken ct)
    {
        var now = clock.GetUtcNow();
        var admin = await db.AdminAccounts.SingleOrDefaultAsync(ct);
        if (admin is null || admin.NormalizedLogin != Logins.Normalize(form.Login))
        {
            hasher.VerifyHashedPassword(Decoy, DecoyHash, form.Password ?? "");
            return await RefuseAsync(form, "auth.login", AuditOutcome.Failure, ct);
        }

        var result = hasher.VerifyHashedPassword(admin, admin.PasswordHash, form.Password ?? "");
        if (admin.LockoutUntil > now)
            return await RefuseAsync(form, "auth.login", AuditOutcome.Denied, ct);

        if (result == PasswordVerificationResult.Failed)
        {
            if (++admin.FailedLoginCount >= MaxFailures)
            {
                admin.FailedLoginCount = 0;
                admin.LockoutUntil = now + Lockout;
                return await RefuseAsync(form, "auth.lockout", AuditOutcome.Denied, ct);
            }
            return await RefuseAsync(form, "auth.login", AuditOutcome.Failure, ct);
        }

        if (result == PasswordVerificationResult.SuccessRehashNeeded)
            admin.PasswordHash = hasher.HashPassword(admin, form.Password!);
        admin.FailedLoginCount = 0;
        admin.LockoutUntil = null;
        admin.LastSuccessfulLoginAt = now;
        Audit.Add(db, clock, ActorType.Admin, "auth.login", AuditOutcome.Success, HttpContext.TraceIdentifier);
        await db.SaveChangesAsync(ct);
        await sessions.StartAsync(HttpContext, PrincipalType.Admin, ct);
        return LocalRedirect(Url.IsLocalUrl(form.ReturnUrl) ? form.ReturnUrl : "/");
    }

    private async Task<IActionResult> RefuseAsync(LoginForm form, string action, AuditOutcome outcome, CancellationToken ct)
    {
        Audit.Add(db, clock, ActorType.Admin, action, outcome, HttpContext.TraceIdentifier);
        await db.SaveChangesAsync(ct);
        ModelState.AddModelError("", Failure);
        Response.StatusCode = StatusCodes.Status400BadRequest;
        return View(new LoginForm { Login = form.Login, ReturnUrl = form.ReturnUrl });
    }
}
