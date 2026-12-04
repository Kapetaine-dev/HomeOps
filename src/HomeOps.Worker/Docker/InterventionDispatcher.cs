using HomeOps.Data;
using HomeOps.Data.Docker;
using Microsoft.EntityFrameworkCore;

namespace HomeOps.Worker.Docker;

/// <summary>
/// Interventions mises en file par le Web (spec §10.2), traitées chaque seconde. Une intervention passe RUNNING avant son
/// envoi au connecteur, qui la journalise avant d'appeler Docker. Sans résultat (délai, réponse perdue, worker arrêté), elle
/// reste RUNNING et son issue est relue dans le journal, jamais renvoyée (REQ-D09) : absente du journal passé le délai de
/// journalisation, elle n'a pas été reçue ; journal illisible trop longtemps, elle devient UNKNOWN. Une commande restée en
/// file au-delà de 2 min (worker arrêté) est close sans envoi. Le résultat d'une
/// commande ne touche jamais aux incidents (REQ-D11) : seul l'état relevé du conteneur est mis à jour. En mode de
/// récupération, rien n'est envoyé ni rapproché : l'exploitant rapproche les interventions restaurées puis lève le mode
/// (spec §10.2, REQ-OPS04).
/// </summary>
public sealed class InterventionDispatcher(IServiceScopeFactory scopes, ConnectorClient connector, TimeProvider clock,
    ILogger<InterventionDispatcher> logger)
    : PeriodicService(scopes, clock, logger, TimeSpan.FromSeconds(1), "Interventions")
{
    private const int Batch = 5;

    /// <summary>Relecture du journal une fois la commande échue, envoi compris.</summary>
    internal static readonly TimeSpan ReconcileAfter = Interventions.CommandTimeout + TimeSpan.FromSeconds(5);

    /// <summary>Absente du journal au-delà : jamais reçue, le connecteur journalisant avant Docker et en 25 s au plus.</summary>
    internal static readonly TimeSpan NotReceivedAfter = TimeSpan.FromMinutes(3);

    /// <summary>Journal illisible au-delà : issue invérifiable, UNKNOWN.</summary>
    internal static readonly TimeSpan GiveUpAfter = TimeSpan.FromMinutes(5);

    internal override async Task RunAsync(HomeOpsDbContext db, CancellationToken ct)
    {
        if (await db.RecoverySinceAsync(ct) is not null)
            return;
        await ReconcileAsync(db, ct);
        await DispatchAsync(db, ct);
    }

    private async Task DispatchAsync(HomeOpsDbContext db, CancellationToken ct)
    {
        var now = Clock.GetUtcNow();
        await db.Interventions.Where(i => i.State == InterventionState.Queued && i.RequestedAt < now - Interventions.QueueTimeout)
            .ExecuteUpdateAsync(u => u.SetProperty(i => i.State, InterventionState.Failed).SetProperty(i => i.CompletedAt, now)
                .SetProperty(i => i.ResultCode, Associations.Expired), ct);
        List<Intervention> claimed;
        await using (var tx = await db.Database.BeginTransactionAsync(ct))
        {
            claimed = await db.Interventions.FromSql(
                    $"SELECT * FROM intervention WHERE state = 'QUEUED' ORDER BY requested_at LIMIT {Batch} FOR UPDATE SKIP LOCKED")
                .AsNoTracking().ToListAsync(ct);
            if (claimed.Count == 0)
                return;
            var ids = claimed.Select(i => i.Id).ToList();
            await db.Interventions.Where(i => ids.Contains(i.Id)).ExecuteUpdateAsync(u => u
                .SetProperty(i => i.State, InterventionState.Running).SetProperty(i => i.DispatchedAt, now), ct);
            await tx.CommitAsync(ct);
        }
        // Envois en parallèle, écritures ensuite sur le seul contexte.
        var results = await Task.WhenAll(claimed.Select(i => i.ConnectorId == connector.Id
            ? connector.SubmitAsync(i, ct)
            : Task.FromResult(CommandResult.Failed(connector.Id is null ? Associations.NotConfigured : "CONNECTOR_MISMATCH"))));
        foreach (var (intervention, result) in claimed.Zip(results))
            await ApplyAsync(db, intervention, result, ct);
    }

    private async Task ReconcileAsync(HomeOpsDbContext db, CancellationToken ct)
    {
        var now = Clock.GetUtcNow();
        var due = now - ReconcileAfter;
        var running = await db.Interventions.AsNoTracking().Where(i => i.State == InterventionState.Running && i.DispatchedAt < due)
            .OrderBy(i => i.DispatchedAt).Take(Batch).ToListAsync(ct);
        // Journal d'un autre connecteur (configuration changée) : illisible d'ici, jamais déclarée non reçue.
        var results = await Task.WhenAll(running.Select(i => i.ConnectorId == connector.Id
            ? connector.FindAsync(i, ct)
            : Task.FromResult(new CommandResult(CommandStatus.Unreachable))));
        foreach (var (intervention, result) in running.Zip(results))
        {
            var age = now - intervention.DispatchedAt!.Value;
            var settled = result.Status switch
            {
                CommandStatus.Done => result,
                CommandStatus.Missing when age > NotReceivedAfter => CommandResult.Failed("OPERATION_NOT_RECEIVED"),
                CommandStatus.Unreachable when age > GiveUpAfter => new CommandResult(CommandStatus.Done, InterventionState.Unknown, "RESULT_UNVERIFIED"),
                _ => null,
            };
            if (settled is not null)
                await ApplyAsync(db, intervention, settled, ct);
        }
    }

    private async Task ApplyAsync(HomeOpsDbContext db, Intervention intervention, CommandResult result, CancellationToken ct)
    {
        if (result is not { Status: CommandStatus.Done, State: { } state }
            || !await SettleAsync(db, intervention, InterventionState.Running, result, Clock.GetUtcNow(), ct))
            return;
        if (state == InterventionState.Unknown)
            Logger.LogWarning("Intervention {Id} : résultat indéterminé ({Code}), conteneur bloqué jusqu'à vérification.", intervention.Id, result.Code);
        else
            Logger.LogInformation("Intervention {Id} : {Action} {State} {Code}.", intervention.Id, intervention.Action, state, result.Code);
    }

    /// <summary>
    /// Résultat final d'une intervention encore dans l'état <paramref name="from"/>, écrit une seule fois ; l'état du
    /// conteneur observé par le connecteur est repris. Faux si l'intervention a changé entre-temps.
    /// </summary>
    internal static async Task<bool> SettleAsync(HomeOpsDbContext db, Intervention intervention, InterventionState from,
        CommandResult result, DateTimeOffset now, CancellationToken ct)
    {
        var state = result.State!.Value;
        var applied = await db.Interventions.Where(i => i.Id == intervention.Id && i.State == from).ExecuteUpdateAsync(u => u
            .SetProperty(i => i.State, state)
            .SetProperty(i => i.CompletedAt, state.IsTerminal() ? now : null)
            .SetProperty(i => i.ResultCode, result.Code), ct);
        if (applied == 1 && result.Container is { } observed)
            await db.DockerAssociations.Where(a => a.Id == intervention.AssociationId && a.InactiveAt == null).ExecuteUpdateAsync(u => u
                .SetProperty(a => a.LastState, observed).SetProperty(a => a.LastObservedAt, now), ct);
        return applied == 1;
    }
}
