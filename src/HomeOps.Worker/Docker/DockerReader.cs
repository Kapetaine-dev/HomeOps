using HomeOps.Data;
using HomeOps.Data.Docker;
using Microsoft.EntityFrameworkCore;

namespace HomeOps.Worker.Docker;

/// <summary>
/// Relevé de l'état des conteneurs associés toutes les 30 s (DEC04) sur chaque liaison active. Refus, échec ou liaison d'un
/// autre connecteur : état inconnu à la date du relevé, jamais un ancien état présenté comme actuel.
/// </summary>
public sealed class DockerReader(IServiceScopeFactory scopes, ConnectorClient connector, TimeProvider clock, ILogger<DockerReader> logger)
    : PeriodicService(scopes, clock, logger, TimeSpan.FromSeconds(Associations.ReadingSeconds), "Relevé des conteneurs")
{
    private string? failure;

    internal override async Task RunAsync(HomeOpsDbContext db, CancellationToken ct)
    {
        var associations = await db.DockerAssociations.Where(a => a.InactiveAt == null)
            .Select(a => new { a.Id, a.ConnectorId, a.ContainerId }).ToListAsync(ct);
        if (associations.Count == 0)
            return;
        var readings = await Task.WhenAll(associations.Select(a => a.ConnectorId == connector.Id
            ? connector.ReadAsync(a.ContainerId, ct)
            : Task.FromResult(new ContainerReading(ReadingOutcome.Refused, Code: "CONNECTOR_MISMATCH"))));
        var now = Clock.GetUtcNow();
        foreach (var (association, reading) in associations.Zip(readings))
            await db.DockerAssociations.Where(a => a.Id == association.Id && a.InactiveAt == null).ExecuteUpdateAsync(u => u
                .SetProperty(a => a.LastState, reading.State ?? DockerState.Unknown).SetProperty(a => a.LastObservedAt, now), ct);
        // Connecteur sans réponse : signalé une fois, puis à son rétablissement.
        var code = readings.FirstOrDefault(r => r.Outcome == ReadingOutcome.Failed)?.Code;
        if (code == failure)
            return;
        if (code is null)
            Logger.LogInformation("Relevé des conteneurs : connecteur rétabli.");
        else
            Logger.LogWarning("Relevé des conteneurs : connecteur sans réponse exploitable ({Code}), état inconnu.", code);
        failure = code;
    }
}
