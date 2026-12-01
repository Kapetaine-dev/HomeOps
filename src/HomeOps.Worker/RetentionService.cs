using HomeOps.Data;

namespace HomeOps.Worker;

/// <summary>
/// Purge quotidienne de la rétention (spec §13.3), à part du heartbeat qu'une longue purge ne doit pas retarder.
/// Un échec est retenté une heure plus tard ; rien n'est purgé sur un schéma d'une autre version (REQ-DEP02).
/// </summary>
public sealed class RetentionService(IServiceScopeFactory scopes, TimeProvider clock, ILogger<RetentionService> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        while (true)
            await Task.Delay(await PurgeAsync(stoppingToken) ? TimeSpan.FromDays(1) : TimeSpan.FromHours(1), clock, stoppingToken);
    }

    private async Task<bool> PurgeAsync(CancellationToken ct)
    {
        try
        {
            await using var scope = scopes.CreateAsyncScope();
            var db = scope.ServiceProvider.GetRequiredService<HomeOpsDbContext>();
            if (!await db.SchemaIsCurrentAsync(ct))
                return false;
            logger.LogInformation("Rétention : {Count} résultats de sonde purgés.", await db.PurgeAsync(clock.GetUtcNow(), ct));
            return true;
        }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            logger.LogError(e, "Purge de rétention impossible : nouvel essai dans une heure.");
            return false;
        }
    }
}
