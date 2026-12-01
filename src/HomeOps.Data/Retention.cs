using Microsoft.EntityFrameworkCore;

namespace HomeOps.Data;

/// <summary>Rétention (spec §13.3) : résultats détaillés et contrôles immédiats terminés conservés 30 jours.</summary>
public static class Retention
{
    public static readonly TimeSpan Results = TimeSpan.FromDays(30);
    private const int Batch = 5_000;

    /// <summary>Purge par lots, sans long verrou sur la table des résultats ; renvoie le nombre de résultats supprimés.</summary>
    public static async Task<int> PurgeAsync(this HomeOpsDbContext db, DateTimeOffset now, CancellationToken ct)
    {
        var cutoff = now - Results;
        int deleted, total = 0;
        do
            total += deleted = await db.ProbeResults.Where(r => r.ObservedAt < cutoff).OrderBy(r => r.ObservedAt).Take(Batch).ExecuteDeleteAsync(ct);
        while (deleted == Batch);
        await db.CheckRequests.Where(r => r.RequestedAt < cutoff && (r.State == CheckRequestState.Done || r.State == CheckRequestState.Failed))
            .ExecuteDeleteAsync(ct);
        return total;
    }
}
