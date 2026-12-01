using HomeOps.Data;

namespace HomeOps.Worker;

/// <summary>Heartbeat du worker (spec §19.1), sur un schéma correspondant à sa version (REQ-DEP02).</summary>
public sealed class Worker(IServiceScopeFactory scopes, TimeProvider clock, ILogger<Worker> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        // Durées sur horloge monotone : un recul de l'horloge système ne retarde pas le heartbeat.
        using var timer = new PeriodicTimer(WorkerHealth.Period, clock);
        var lag = TimeSpan.Zero;
        while (true)
        {
            var started = clock.GetTimestamp();
            await BeatAsync(lag, stoppingToken);
            await timer.WaitForNextTickAsync(stoppingToken);
            lag = clock.GetElapsedTime(started) - WorkerHealth.Period;
        }
    }

    private async Task BeatAsync(TimeSpan lag, CancellationToken ct)
    {
        try
        {
            await using var scope = scopes.CreateAsyncScope();
            if (!await scope.ServiceProvider.GetRequiredService<HomeOpsDbContext>().TryBeatAsync(clock.GetUtcNow(), lag, ct))
                logger.LogError("Schéma de base incompatible avec cette version : aucun traitement (REQ-DEP02).");
        }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            logger.LogError(e, "Heartbeat impossible.");
        }
    }
}
