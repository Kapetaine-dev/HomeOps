using HomeOps.Data;

namespace HomeOps.Worker;

/// <summary>
/// Traitement périodique du worker : rien ne tourne sur un schéma d'une autre version (REQ-DEP02), contrôlé au démarrage
/// et après chaque panne ; une panne qui dure n'est journalisée qu'à son début, puis à son rétablissement.
/// </summary>
public abstract class PeriodicService(IServiceScopeFactory scopes, TimeProvider clock, ILogger logger, TimeSpan period, string name)
    : BackgroundService
{
    protected TimeProvider Clock => clock;
    protected ILogger Logger => logger;

    internal abstract Task RunAsync(HomeOpsDbContext db, CancellationToken ct);

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(period, clock);
        var (current, failing) = (false, false);
        do
        {
            try
            {
                await using var scope = scopes.CreateAsyncScope();
                var db = scope.ServiceProvider.GetRequiredService<HomeOpsDbContext>();
                if (!current && !(current = await db.SchemaIsCurrentAsync(stoppingToken)))
                {
                    if (!failing)
                        logger.LogError("{Name} : schéma de base incompatible avec cette version, rien n'est traité (REQ-DEP02).", name);
                    failing = true;
                    continue;
                }
                await RunAsync(db, stoppingToken);
                if (failing)
                    logger.LogInformation("{Name} rétabli.", name);
                failing = false;
            }
            catch (Exception e) when (!stoppingToken.IsCancellationRequested)
            {
                if (!failing)
                    logger.LogError(e, "{Name} interrompu : nouvel essai à l'échéance suivante.", name);
                (current, failing) = (false, true);
            }
        } while (await timer.WaitForNextTickAsync(stoppingToken));
    }
}
