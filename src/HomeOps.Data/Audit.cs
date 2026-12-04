namespace HomeOps.Data;

/// <summary>Trace d'audit (REQ-SEC06), ajoutée au contexte et enregistrée avec l'opération qu'elle décrit.</summary>
public static class Audit
{
    public static void Add(HomeOpsDbContext db, TimeProvider clock, ActorType actor, string action, AuditOutcome outcome,
        string? correlationId = null, DateTimeOffset? at = null, Guid? targetId = null, string? actorId = null) =>
        db.AuditEvents.Add(new AuditEvent
        {
            OccurredAt = at ?? clock.GetUtcNow(),
            ActorType = actor,
            ActorId = actorId,
            Action = action,
            TargetId = targetId,
            Outcome = outcome,
            CorrelationId = correlationId,
        });
}
