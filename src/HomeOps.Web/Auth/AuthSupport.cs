using HomeOps.Data;
using Microsoft.EntityFrameworkCore;

namespace HomeOps.Web.Auth;

public static class Logins
{
    public static string Normalize(string? login) => (login ?? "").Trim().ToLowerInvariant();
}

public static class RateLimits
{
    public const string Auth = "auth";
}

public static class Audit
{
    public static void Add(HomeOpsDbContext db, TimeProvider clock, ActorType actor, string action, AuditOutcome outcome,
        string? correlationId = null, DateTimeOffset? at = null, Guid? targetId = null) =>
        db.AuditEvents.Add(new AuditEvent
        {
            OccurredAt = at ?? clock.GetUtcNow(),
            ActorType = actor,
            Action = action,
            TargetId = targetId,
            Outcome = outcome,
            CorrelationId = correlationId,
        });
}

/// <summary>Compteur d'échecs et verrouillage atomiques (REQ-A04), partagés par la connexion et le changement de mot de passe.</summary>
public sealed class LoginGuard(HomeOpsDbContext db, TimeProvider clock)
{
    public const int MaxFailures = 5;
    public static readonly TimeSpan Lockout = TimeSpan.FromMinutes(15);

    public Task<bool> IsLockedAsync(CancellationToken ct)
    {
        var now = clock.GetUtcNow();
        return db.AdminAccounts.AnyAsync(a => a.LockoutUntil > now, ct);
    }

    /// <summary>Incrémente en une seule instruction ; renvoie vrai si cet échec déclenche le verrouillage.</summary>
    public async Task<bool> RecordFailureAsync(CancellationToken ct)
    {
        var lockedUntil = ToMicroseconds(clock.GetUtcNow() + Lockout);
        await db.AdminAccounts.ExecuteUpdateAsync(u => u
            .SetProperty(a => a.FailedLoginCount, a => a.FailedLoginCount + 1 >= MaxFailures ? 0 : a.FailedLoginCount + 1)
            .SetProperty(a => a.LockoutUntil, a => a.FailedLoginCount + 1 >= MaxFailures ? lockedUntil : a.LockoutUntil), ct);
        return await db.AdminAccounts.AnyAsync(a => a.LockoutUntil == lockedUntil, ct);
    }

    /// <summary>N'enregistre la réussite que si le compte n'est pas verrouillé à cet instant.</summary>
    public async Task<bool> TrySucceedAsync(DateTimeOffset now, string passwordHash, CancellationToken ct) =>
        await db.AdminAccounts.Where(a => a.LockoutUntil == null || a.LockoutUntil <= now)
            .ExecuteUpdateAsync(u => u
                .SetProperty(a => a.FailedLoginCount, 0)
                .SetProperty(a => a.LockoutUntil, (DateTimeOffset?)null)
                .SetProperty(a => a.LastSuccessfulLoginAt, now)
                .SetProperty(a => a.PasswordHash, passwordHash), ct) == 1;

    /// <summary>PostgreSQL stocke la microseconde : la valeur comparée doit avoir la même précision.</summary>
    public static DateTimeOffset ToMicroseconds(DateTimeOffset value) =>
        new(value.Ticks - value.Ticks % 10, TimeSpan.Zero);
}

/// <summary>L'instance est vierge tant que l'initialisation n'a pas abouti ; une fois initialisée, elle le reste.</summary>
public sealed class InstanceState
{
    private volatile bool initialized;

    public async Task<bool> IsInitializedAsync(HomeOpsDbContext db, CancellationToken ct) =>
        initialized || (initialized = await db.InstanceSettings.AnyAsync(s => s.InitializedAt != null, ct));
}
