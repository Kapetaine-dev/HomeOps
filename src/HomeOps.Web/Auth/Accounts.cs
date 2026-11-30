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
        string? correlationId = null) =>
        db.AuditEvents.Add(new AuditEvent
        {
            OccurredAt = clock.GetUtcNow(),
            ActorType = actor,
            Action = action,
            Outcome = outcome,
            CorrelationId = correlationId,
        });
}

/// <summary>L'instance est vierge tant que l'initialisation n'a pas abouti ; une fois initialisée, elle le reste.</summary>
public sealed class InstanceState
{
    private volatile bool initialized;

    public async Task<bool> IsInitializedAsync(HomeOpsDbContext db, CancellationToken ct) =>
        initialized || (initialized = await db.InstanceSettings.AnyAsync(s => s.InitializedAt != null, ct));
}
