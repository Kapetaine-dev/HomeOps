using HomeOps.Data;
using HomeOps.Web.Auth;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.EntityFrameworkCore;

namespace HomeOps.Web.Controllers;

/// <summary>ACC-04 : création unique et atomique du compte administrateur (REQ-A01, REQ-A02).</summary>
[AllowAnonymous]
[Route("setup")]
public sealed class SetupController(HomeOpsDbContext db, InstanceState state, Secrets secrets, PasswordPolicy policy,
    IPasswordHasher<AdminAccount> hasher, TimeProvider clock) : Controller
{
    [HttpGet("")]
    public async Task<IActionResult> Index(CancellationToken ct) =>
        await state.IsInitializedAsync(db, ct) ? NotFound() : View(new SetupForm());

    [HttpPost("")]
    [EnableRateLimiting(RateLimits.Auth)]
    public async Task<IActionResult> Create(SetupForm form, CancellationToken ct)
    {
        if (await state.IsInitializedAsync(db, ct)) return Closed();

        if (!secrets.MatchesBootstrap(form.Secret))
        {
            Audit.Add(db, clock, ActorType.Anonymous, "setup.create", AuditOutcome.Denied, HttpContext.TraceIdentifier);
            await db.SaveChangesAsync(ct);
            ModelState.AddModelError(nameof(form.Secret), "Code d'installation incorrect.");
            return Invalid(form);
        }

        var login = form.Login?.Trim() ?? "";
        if (login.Length is 0 or > 80 || login.Any(char.IsControl))
            ModelState.AddModelError(nameof(form.Login), "L'identifiant doit contenir de 1 à 80 caractères.");
        if (policy.Validate(form.Password, login) is { } error)
            ModelState.AddModelError(nameof(form.Password), error);
        else if (form.Password != form.Confirmation)
            ModelState.AddModelError(nameof(form.Confirmation), "La confirmation ne correspond pas au mot de passe.");
        if (!ModelState.IsValid) return Invalid(form);

        var now = clock.GetUtcNow();
        var admin = new AdminAccount { Login = login, NormalizedLogin = Logins.Normalize(login), PasswordHash = "", CreatedAt = now };
        admin.PasswordHash = hasher.HashPassword(admin, form.Password!);

        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        await db.Database.ExecuteSqlAsync($"INSERT INTO instance_settings (id) VALUES (1) ON CONFLICT DO NOTHING", ct);
        await db.Database.ExecuteSqlAsync($"SELECT 1 FROM instance_settings WHERE id = 1 FOR UPDATE", ct);
        var settings = await db.InstanceSettings.SingleAsync(ct);
        if (settings.InitializedAt is not null) return Closed();

        settings.InitializedAt = now;
        db.AdminAccounts.Add(admin);
        Audit.Add(db, clock, ActorType.Anonymous, "setup.create", AuditOutcome.Success, HttpContext.TraceIdentifier);
        await db.SaveChangesAsync(ct);
        await transaction.CommitAsync(ct);

        Response.StatusCode = StatusCodes.Status201Created;
        return View("Done", login);
    }

    private ViewResult Invalid(SetupForm form)
    {
        Response.StatusCode = StatusCodes.Status400BadRequest;
        return View("Index", new SetupForm { Login = form.Login });
    }

    private ViewResult Closed()
    {
        Response.StatusCode = StatusCodes.Status409Conflict;
        return View("Closed");
    }
}
