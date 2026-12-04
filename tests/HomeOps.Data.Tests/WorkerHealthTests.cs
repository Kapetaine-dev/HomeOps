using Microsoft.EntityFrameworkCore;

namespace HomeOps.Data.Tests;

/// <summary>
/// REQ-DEP02 et §19.1 : le worker ne se signale vivant que sur un schéma correspondant à sa version, et plus du tout après
/// un arrêt propre.
/// </summary>
public sealed class WorkerHealthTests(PostgresFixture pg) : IClassFixture<PostgresFixture>
{
    [Fact]
    public async Task Worker_beats_on_the_current_schema_and_stays_silent_otherwise()
    {
        var ct = TestContext.Current.CancellationToken;
        var database = await pg.CreateDatabaseAsync("heartbeat");
        await PostgresFixture.MigrateAsync(database);
        var now = new DateTimeOffset(2026, 12, 1, 8, 0, 0, TimeSpan.Zero);
        await using var db = PostgresFixture.Context(database);

        Assert.True(await db.TryBeatAsync(now, TimeSpan.FromMilliseconds(12), ct));
        Assert.True(await db.IsAliveAsync(now + WorkerHealth.MaxAge, ct));
        Assert.False(await db.IsAliveAsync(now + WorkerHealth.MaxAge + TimeSpan.FromSeconds(1), ct));

        // Arrêt propre : réputé arrêté aussitôt, sans attendre 90 s ; le battement suivant, dans son propre contexte comme
        // chaque battement du worker, le déclare de nouveau vivant.
        await db.MarkStoppingAsync(ct);
        Assert.False(await db.IsAliveAsync(now, ct));
        await using (var restarted = PostgresFixture.Context(database))
            Assert.True(await restarted.TryBeatAsync(now, TimeSpan.Zero, ct));
        Assert.True(await db.IsAliveAsync(now, ct));

        await db.Database.ExecuteSqlRawAsync("""
            DELETE FROM migrations."__EFMigrationsHistory"
            WHERE migration_id = (SELECT max(migration_id) FROM migrations."__EFMigrationsHistory")
            """, ct);
        Assert.False(await db.TryBeatAsync(now.AddMinutes(5), TimeSpan.Zero, ct));
        Assert.False(await db.IsAliveAsync(now.AddMinutes(5), ct));
    }
}
