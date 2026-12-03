using HomeOps.Data;
using HomeOps.Data.Docker;
using Microsoft.EntityFrameworkCore;

namespace HomeOps.Worker.Docker;

/// <summary>
/// Vérifications de conteneur demandées par le Web avant une association (SRV-03, ARB-R17), traitées chaque seconde : DONE
/// avec la réponse du connecteur (état observé ou refus), FAILED sans réponse exploitable. Une demande que le Web n'attend
/// plus est close sans appel (FAILED, EXPIRED).
/// </summary>
public sealed class ContainerChecker(IServiceScopeFactory scopes, ConnectorClient connector, TimeProvider clock, ILogger<ContainerChecker> logger)
    : PeriodicService(scopes, clock, logger, TimeSpan.FromSeconds(1), "Vérification des conteneurs")
{
    private const int Batch = 5;

    internal override async Task RunAsync(HomeOpsDbContext db, CancellationToken ct)
    {
        var stale = Clock.GetUtcNow() - Associations.Wait;
        await db.ContainerChecks.Where(c => c.State == ContainerCheckState.Pending && c.RequestedAt < stale).ExecuteUpdateAsync(u => u
            .SetProperty(c => c.State, ContainerCheckState.Failed).SetProperty(c => c.ResultCode, Associations.Expired), ct);
        var pending = await db.ContainerChecks.Where(c => c.State == ContainerCheckState.Pending).OrderBy(c => c.RequestedAt).Take(Batch)
            .Select(c => new { c.Id, c.ContainerId }).ToListAsync(ct);
        // Appels en parallèle, écritures ensuite sur le seul contexte : une réponse arrivée après l'abandon du Web est ignorée.
        var readings = await Task.WhenAll(pending.Select(c => connector.ReadAsync(c.ContainerId, ct)));
        var now = Clock.GetUtcNow();
        foreach (var (check, reading) in pending.Zip(readings))
        {
            var answered = reading.Outcome != ReadingOutcome.Failed;
            await db.ContainerChecks.Where(c => c.Id == check.Id && c.State == ContainerCheckState.Pending).ExecuteUpdateAsync(u => u
                .SetProperty(c => c.State, answered ? ContainerCheckState.Done : ContainerCheckState.Failed)
                .SetProperty(c => c.ConnectorId, answered ? connector.Id : null)
                .SetProperty(c => c.ResultCode, reading.Code)
                .SetProperty(c => c.ObservedState, reading.State)
                .SetProperty(c => c.ObservedAt, reading.State is null ? null : now), ct);
        }
    }
}
