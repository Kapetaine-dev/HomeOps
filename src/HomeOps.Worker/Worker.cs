using HomeOps.Data;

namespace HomeOps.Worker;

/// <summary>Heartbeat toutes les 30 s (spec §19.1) et purge quotidienne de la rétention (§13.3).</summary>
public sealed class Worker(IServiceScopeFactory scopes, TimeProvider clock, ILogger<Worker> logger) : BackgroundService
{
    private static readonly TimeSpan PurgePeriod = TimeSpan.FromDays(1);

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        // Durées sur horloge monotone : un recul de l'horloge système ne retarde ni le heartbeat ni la purge.
        using var timer = new PeriodicTimer(WorkerHealth.Period, clock);
        var lag = TimeSpan.Zero;
        long? purged = null;
        while (true)
        {
            var started = clock.GetTimestamp();
            if (await BeatAsync(lag, stoppingToken) && (purged is null || clock.GetElapsedTime(purged.Value) >= PurgePeriod)
                && await PurgeAsync(stoppingToken))
                purged = started;
            await timer.WaitForNextTickAsync(stoppingToken);
            lag = clock.GetElapsedTime(started) - WorkerHealth.Period;
        }
    }

    private async Task<bool> BeatAsync(TimeSpan lag, CancellationToken ct)
    {
        try
        {
            await using var scope = scopes.CreateAsyncScope();
            if (await scope.ServiceProvider.GetRequiredService<HomeOpsDbContext>().TryBeatAsync(clock.GetUtcNow(), lag, ct))
                return true;
            logger.LogError("Schéma de base incompatible avec cette version : aucun traitement (REQ-DEP02).");
        }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            logger.LogError(e, "Heartbeat impossible.");
        }
        return false;
    }

    private async Task<bool> PurgeAsync(CancellationToken ct)
    {
        try
        {
            await using var scope = scopes.CreateAsyncScope();
            var deleted = await scope.ServiceProvider.GetRequiredService<HomeOpsDbContext>().PurgeAsync(clock.GetUtcNow(), ct);
            logger.LogInformation("Rétention : {Count} résultats de sonde purgés.", deleted);
            return true;
        }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            logger.LogError(e, "Purge de rétention impossible : nouvel essai au prochain cycle.");
            return false;
        }
    }
}
