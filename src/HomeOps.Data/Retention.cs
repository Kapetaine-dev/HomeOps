using Microsoft.EntityFrameworkCore;

namespace HomeOps.Data;

/// <summary>
/// Rétention (spec §13.3, REQ-B02) : résultats détaillés, contrôles immédiats, vérifications de conteneur et de prise,
/// courriels terminés et historique énergétique conservés 30 jours ; audit 90 jours ; sessions
/// jusqu'à leur expiration. Côté énergie, un relevé référencé par un intervalle
/// conservé reste (relevé frontière), une époque disparaît quand plus rien ne la référence, et une source désactivée depuis
/// 30 jours, avec son adresse et son mot de passe, quand elle n'a plus d'historique. Chaque lot énergétique verrouille
/// d'abord les sources, comme l'ingestion et l'enregistrement des réglages : un relevé en cours d'écriture garde sa référence.
/// </summary>
public static class Retention
{
    public static readonly TimeSpan Results = TimeSpan.FromDays(30);
    private static readonly TimeSpan Audit = TimeSpan.FromDays(90);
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
            DELETE FROM energy_check WHERE id IN
                (SELECT id FROM energy_check WHERE requested_at < {cutoff} AND state <> 'PENDING' LIMIT {Batch})
            """, ct));
        await BatchesAsync(() => db.Database.ExecuteSqlInterpolatedAsync($"""
            DELETE FROM notification_outbox WHERE id IN
                (SELECT id FROM notification_outbox WHERE created_at < {cutoff} AND state <> 'PENDING' LIMIT {Batch})
            """, ct));
        await BatchesAsync(() => db.Database.ExecuteSqlInterpolatedAsync(
            $"DELETE FROM audit_event WHERE id IN (SELECT id FROM audit_event WHERE occurred_at < {now - Audit} LIMIT {Batch})", ct));
        await BatchesAsync(() => db.Database.ExecuteSqlInterpolatedAsync(
            $"DELETE FROM auth_session WHERE id_hash IN (SELECT id_hash FROM auth_session WHERE absolute_expires_at < {now} LIMIT {Batch})", ct));
        await EnergyBatchesAsync(db,
            $"DELETE FROM energy_interval WHERE id IN (SELECT id FROM energy_interval WHERE end_at < {cutoff} LIMIT {Batch})", ct);
        await EnergyBatchesAsync(db, $"""
            DELETE FROM energy_reading WHERE id IN
                (SELECT r.id FROM energy_reading r WHERE r.observed_at < {cutoff}
                    AND NOT EXISTS (SELECT 1 FROM energy_interval i WHERE i.start_reading_id = r.id)
                    AND NOT EXISTS (SELECT 1 FROM energy_interval i WHERE i.end_reading_id = r.id) LIMIT {Batch})
            """, ct);
        await EnergyBatchesAsync(db, $"""
            DELETE FROM energy_epoch WHERE id IN
                (SELECT e.id FROM energy_epoch e WHERE e.started_at < {cutoff}
                    AND NOT EXISTS (SELECT 1 FROM energy_reading r WHERE r.epoch_id = e.id)
                    AND NOT EXISTS (SELECT 1 FROM energy_interval i WHERE i.epoch_id = e.id) LIMIT {Batch})
            """, ct);
        await EnergyBatchesAsync(db, $"""
            DELETE FROM energy_source WHERE id IN
                (SELECT s.id FROM energy_source s WHERE NOT s.enabled AND s.configured_at < {cutoff}
                    AND NOT EXISTS (SELECT 1 FROM energy_epoch e WHERE e.source_id = s.id)
                    AND NOT EXISTS (SELECT 1 FROM energy_reading r WHERE r.source_id = s.id) LIMIT {Batch})
            """, ct);
        return results;
    }

    private static Task<int> EnergyBatchesAsync(HomeOpsDbContext db, FormattableString deleteBatch, CancellationToken ct) => BatchesAsync(async () =>
    {
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        await db.Database.ExecuteSqlRawAsync("SELECT 1 FROM energy_source ORDER BY id FOR UPDATE", ct);
        var deleted = await db.Database.ExecuteSqlInterpolatedAsync(deleteBatch, ct);
        await tx.CommitAsync(ct);
        return deleted;
    });

    private static async Task<int> BatchesAsync(Func<Task<int>> deleteBatch)
    {
        int deleted, total = 0;
        do
            total += deleted = await deleteBatch();
        while (deleted == Batch);
        return total;
    }
}
