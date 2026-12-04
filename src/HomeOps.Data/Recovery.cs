using Microsoft.EntityFrameworkCore;

namespace HomeOps.Data;

/// <summary>
/// Mode de récupération (spec §19.2, REQ-OPS04) : posé par la restauration, il retient commandes et courriels jusqu'à sa
/// levée explicite par l'exploitant, après rapprochement des interventions restaurées avec le journal du connecteur.
/// </summary>
public static class Recovery
{
    /// <summary>Date de la restauration qui a posé le mode, ou null hors récupération.</summary>
    public static Task<DateTimeOffset?> RecoverySinceAsync(this HomeOpsDbContext db, CancellationToken ct) =>
        db.InstanceSettings.Select(s => s.RecoverySince).SingleOrDefaultAsync(ct);
}
