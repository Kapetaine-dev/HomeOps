using Microsoft.EntityFrameworkCore;

namespace HomeOps.Data;

/// <summary>
/// Rétention (spec §13.3, REQ-B02) : résultats détaillés, contrôles immédiats, vérifications de conteneur et courriels
/// terminés conservés 30 jours.
/// </summary>
public static class Retention
{
    public static readonly TimeSpan Results = TimeSpan.FromDays(30);
    private const int Batch = 1_000;

    /// <summary>Purge par lots de 1000 au plus, sans long verrou ; renvoie le nombre de résultats supprimés.</summary>
    public static async Task<int> PurgeAsync(this HomeOpsDbContext db, DateTimeOffset now, CancellationToken ct)
    {
        var cutoff = now - Results;
        var results = await BatchesAsync(() => db.Database.ExecuteSqlInterpolatedAsync(
            $"DELETE FROM probe_result WHERE id IN (SELECT id FROM probe_result WHERE observed_at < {cutoff} LIMIT {Batch})", ct));
        await BatchesAsync(() => db.Database.ExecuteSqlInterpolatedAsync($"""
            DELETE FROM check_request WHERE id IN
                (SELECT id FROM check_request WHERE requested_at < {cutoff} AND state IN ('DONE', 'FAILED') LIMIT {Batch})
            """, ct));
        await BatchesAsync(() => db.Database.ExecuteSqlInterpolatedAsync($"""
            DELETE FROM container_check WHERE id IN
                (SELECT id FROM container_check WHERE requested_at < {cutoff} AND state <> 'PENDING' LIMIT {Batch})
            """, ct));
        await BatchesAsync(() => db.Database.ExecuteSqlInterpolatedAsync($"""
            DELETE FROM notification_outbox WHERE id IN
                (SELECT id FROM notification_outbox WHERE created_at < {cutoff} AND state <> 'PENDING' LIMIT {Batch})
            """, ct));
        return results;
    }

    private static async Task<int> BatchesAsync(Func<Task<int>> deleteBatch)
    {
        int deleted, total = 0;
        do
            total += deleted = await deleteBatch();
        while (deleted == Batch);
        return total;
    }
}
