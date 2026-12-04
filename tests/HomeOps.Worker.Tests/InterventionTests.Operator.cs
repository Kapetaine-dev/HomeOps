using HomeOps.Connector;
using HomeOps.Connector.Tests;
using HomeOps.Data;
using HomeOps.Data.Docker;
using HomeOps.Worker.Docker;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace HomeOps.Worker.Tests;

/// <summary>
/// Procédures de l'exploitant (REC20, REC29) : levée contrôlée du verrou d'une intervention UNKNOWN, worker arrêté et
/// journal du connecteur relu ; mode de récupération après restauration, rien d'envoyé avant le rapprochement des
/// interventions restaurées avec le journal, jamais rejouées.
/// </summary>
public sealed partial class InterventionTests
{
    private const string Verified = "Vérifié dans Docker : conteneur en marche, aucune commande active";

    private Journal ConnectorJournal => connector.App.Services.GetRequiredService<Journal>();

    /// <summary>Opération reçue par le connecteur pour cette intervention, RUNNING jusqu'à sa fin éventuelle.</summary>
    private void Journaled(Intervention intervention, string? finished = null)
    {
        Assert.Equal(StartResult.Started, ConnectorJournal.TryStart(new Operation(intervention.Id, intervention.ContainerId,
            EnumNames<InterventionAction>.Write(intervention.Action).ToLowerInvariant(), Convert.ToHexStringLower(intervention.RequestHash),
            "RUNNING", null, null, DateTime.UtcNow, null)));
        if (finished is not null)
            ConnectorJournal.Finish(intervention.Id, finished, null, "running");
    }

    private async Task UnknownAsync(Guid id)
    {
        await using var db = Db();
        await db.Interventions.Where(i => i.Id == id).ExecuteUpdateAsync(u => u
            .SetProperty(i => i.State, InterventionState.Unknown).SetProperty(i => i.ResultCode, "RESULT_UNVERIFIED"), Ct);
    }

    private async Task<(int Code, string Output)> ReleaseAsync(ConnectorClient client, Guid id, string input = $"Alice\n{Verified}\n")
    {
        await using var db = Db();
        var output = new StringWriter();
        var code = await Operator.ReleaseAsync(db, client, TimeProvider.System, id.ToString(), new StringReader(input), output, Ct);
        return (code, output.ToString());
    }

    private async Task<(int Code, string Output)> EndRecoveryAsync(ConnectorClient client, string input = "Alice\n", bool force = false)
    {
        await using var db = Db();
        var output = new StringWriter();
        return (await Operator.EndRecoveryAsync(db, client, TimeProvider.System, new StringReader(input), output, force, Ct), output.ToString());
    }

    private async Task RecoveryAsync()
    {
        await using var db = Db();
        db.InstanceSettings.Add(new InstanceSettings { RecoverySince = DateTimeOffset.UtcNow.AddMinutes(-5) });
        await db.SaveChangesAsync(Ct);
    }

    [Fact]
    public async Task An_unknown_lock_is_released_with_the_worker_stopped_and_its_history_stays_unknown()
    {
        using var client = Client();
        var service = await ServiceAsync(client, web);
        var restart = await EnqueueAsync(service, InterventionAction.Restart);
        await SentAsync(restart.Id, TimeSpan.FromMinutes(1));
        Journaled(restart);
        await UnknownAsync(restart.Id);
        await using (var db = Db())
            Assert.True(await db.TryBeatAsync(DateTimeOffset.UtcNow, TimeSpan.Zero, Ct));

        // Worker en marche : refus avant toute question (spec §10.2 : « arrêter le dispatcher »).
        var (code, output) = await ReleaseAsync(client, restart.Id);
        Assert.Equal(1, code);
        Assert.StartsWith("Le worker tourne : l'arrêter d'abord", output);
        await using (var db = Db())
            await db.MarkStoppingAsync(Ct);

        // Le connecteur exécute encore l'opération : refus.
        (code, output) = await ReleaseAsync(client, restart.Id);
        Assert.Equal(1, code);
        Assert.Contains("Journal du connecteur : opération en cours.", output);

        // Opérateur ou motif absents : rien n'est écrit, le conteneur reste bloqué.
        ConnectorJournal.Finish(restart.Id, "SUCCEEDED", null, "running");
        (code, output) = await ReleaseAsync(client, restart.Id, "\n");
        Assert.Equal((1, true), (code, output.Contains("Opérateur requis")));
        (code, output) = await ReleaseAsync(client, restart.Id, $"Alice\n{new string('x', 501)}\n");
        Assert.Equal((1, true), (code, output.Contains("Motif requis")));
        await using (var db = Db())
            Assert.True(await db.Interventions.Blocking().AnyAsync(i => i.Id == restart.Id, Ct));

        // Levée : journal affiché, date, opérateur et motif enregistrés à part, historique UNKNOWN conservé (§10.3).
        (code, output) = await ReleaseAsync(client, restart.Id);
        Assert.Equal(0, code);
        Assert.Contains("Journal du connecteur : SUCCEEDED", output);
        var released = await ReloadAsync(restart.Id);
        Assert.Equal((InterventionState.Unknown, "RESULT_UNVERIFIED", "Alice", Verified),
            (released.State, released.ResultCode, released.VerifiedBy, released.LockReleaseReason));
        Assert.NotNull(released.LockReleasedAt);
        await using (var db = Db())
        {
            var audit = await db.AuditEvents.AsNoTracking().SingleAsync(e => e.Action == "docker.lock_release", Ct);
            Assert.Equal((ActorType.Operator, "Alice", (Guid?)restart.Id, AuditOutcome.Success), (audit.ActorType, audit.ActorId, audit.TargetId, audit.Outcome));
        }
        (code, output) = await ReleaseAsync(client, restart.Id);
        Assert.Equal((1, "Aucun verrou à lever : intervention UNKNOWN, verrou déjà levé."), (code, output.Trim()));

        // Conteneur de nouveau libre ; seule une intervention UNKNOWN se lève.
        var start = await EnqueueAsync(service, InterventionAction.Start);
        (code, output) = await ReleaseAsync(client, start.Id);
        Assert.Equal((1, "Aucun verrou à lever : intervention QUEUED."), (code, output.Trim()));
        (code, output) = await ReleaseAsync(client, Guid.NewGuid());
        Assert.Equal((1, "Intervention inconnue."), (code, output.Trim()));

        // Connecteur injoignable : la vérification se fait sur l'hôte piloté, la levée reste possible.
        await UnknownAsync(start.Id);
        await connector.DisposeAsync();
        (code, output) = await ReleaseAsync(client, start.Id);
        connector = await ConnectorHost.StartAsync(docker, [web.Id, homeops.Id], restarted: connector);
        Assert.Equal(0, code);
        Assert.Contains("Journal du connecteur : injoignable.", output);
        Assert.Empty(docker.Actions);
    }

    [Fact]
    public async Task During_recovery_nothing_is_sent_and_ending_it_reconciles_restored_interventions_without_replay()
    {
        using var client = Client();
        // Journal du connecteur antérieur aux demandes restaurées : une absence y prouve la non-réception.
        connector.JournalCreated(DateTime.UtcNow - Operator.JournalRetention - TimeSpan.FromDays(1));
        async Task<Intervention> RestoredAsync(InterventionAction action, TimeSpan? sent = null, string? connectorId = null)
        {
            var intervention = await EnqueueAsync(await ServiceAsync(client, docker.Add(), connectorId), action);
            await using var db = Db();
            await db.Interventions.Where(i => i.Id == intervention.Id).ExecuteUpdateAsync(u => u
                .SetProperty(i => i.RequestedAt, DateTimeOffset.UtcNow.AddHours(-1)), Ct);
            if (sent is { } age)
                await SentAsync(intervention.Id, age);
            return intervention;
        }
        var unsent = await RestoredAsync(InterventionAction.Restart);
        var sentAfterBackup = await RestoredAsync(InterventionAction.Start);
        Journaled(sentAfterBackup, "SUCCEEDED");
        var lost = await RestoredAsync(InterventionAction.Restart, sent: TimeSpan.FromHours(1));
        var executing = await RestoredAsync(InterventionAction.Restart, sent: TimeSpan.FromMinutes(1));
        Journaled(executing);
        var elsewhere = await RestoredAsync(InterventionAction.Restart, sent: TimeSpan.FromHours(1), connectorId: "https://ancien-connecteur:8443");
        // Demandée avant la durée de conservation du journal : absente, elle a pu être exécutée puis purgée.
        var old = await RestoredAsync(InterventionAction.Stop);
        await using (var db = Db())
            await db.Interventions.Where(i => i.Id == old.Id).ExecuteUpdateAsync(u => u
                .SetProperty(i => i.RequestedAt, DateTimeOffset.UtcNow - Operator.JournalRetention - TimeSpan.FromHours(1)), Ct);
        await RecoveryAsync();
        DateTimeOffset? Observed() { using var db = Db(); return db.DockerAssociations.Where(a => a.Id == sentAfterBackup.AssociationId).Select(a => a.LastObservedAt).Single(); }
        var observed = Observed();

        // Mode de récupération : ni envoi, ni expiration, ni relecture du journal (REQ-OPS04).
        await RunAsync(client);
        Assert.Equal(InterventionState.Queued, (await ReloadAsync(unsent.Id)).State);
        Assert.Equal(InterventionState.Running, (await ReloadAsync(lost.Id)).State);

        var started = DateTimeOffset.UtcNow;
        var (code, output) = await EndRecoveryAsync(client);
        Assert.Equal(0, code);
        Assert.Contains($"  {unsent.Id} RESTART QUEUED : FAILED {Interventions.RestoredNotSent}", output); // rapprochement affiché avant l'opérateur
        Assert.Contains("Mode de récupération levé : commandes et courriels réactivés ; 6 intervention(s) rapprochée(s)", output);
        async Task<(InterventionState, string?)> OutcomeAsync(Intervention intervention)
        {
            var reloaded = await ReloadAsync(intervention.Id);
            return (reloaded.State, reloaded.ResultCode);
        }
        Assert.Equal((InterventionState.Failed, Interventions.RestoredNotSent), await OutcomeAsync(unsent));
        Assert.Null((await ReloadAsync(unsent.Id)).DispatchedAt);
        Assert.Equal((InterventionState.Succeeded, (string?)null), await OutcomeAsync(sentAfterBackup));
        Assert.Equal((InterventionState.Failed, "OPERATION_NOT_RECEIVED"), await OutcomeAsync(lost));
        Assert.Equal((InterventionState.Running, (string?)null), await OutcomeAsync(executing));
        Assert.True((await ReloadAsync(executing.Id)).DispatchedAt >= started); // suivie par le worker après la levée
        Assert.Equal((InterventionState.Unknown, "RESULT_UNVERIFIED"), await OutcomeAsync(elsewhere));
        Assert.Equal((InterventionState.Unknown, "RESULT_UNVERIFIED"), await OutcomeAsync(old));
        await using (var db = Db())
        {
            Assert.Null(await db.RecoverySinceAsync(Ct));
            Assert.Equal(1, await db.AuditEvents.CountAsync(e => e.Action == "recovery.end" && e.ActorType == ActorType.Operator && e.ActorId == "Alice", Ct));
        }
        Assert.Equal(observed, Observed()); // état du conteneur du journal, peut-être ancien : jamais présenté comme relevé (§7.4)
        (code, output) = await EndRecoveryAsync(client);
        Assert.Equal((0, "L'instance n'est pas en mode de récupération."), (code, output.Trim()));
        Assert.Empty(docker.Actions); // aucune commande restaurée renvoyée

        // Mode levé : le worker envoie de nouveau les commandes.
        var restart = await EnqueueAsync(await ServiceAsync(client, web), InterventionAction.Restart);
        await RunAsync(client);
        Assert.Equal(InterventionState.Succeeded, (await ReloadAsync(restart.Id)).State);
        Assert.StartsWith($"restart {web.Id}", Assert.Single(docker.Actions));
    }

    [Fact]
    public async Task Ending_recovery_needs_an_operator_and_a_readable_journal_and_never_trusts_a_recreated_one()
    {
        using var client = Client();
        var restored = await EnqueueAsync(await ServiceAsync(client, docker.Add()), InterventionAction.Restart);
        await RecoveryAsync();
        async Task Unchanged()
        {
            Assert.Equal(InterventionState.Queued, (await ReloadAsync(restored.Id)).State);
            await using var db = Db();
            Assert.NotNull(await db.RecoverySinceAsync(Ct));
        }

        // Journal recréé depuis la demande (volume perdu) : l'absence ne prouve rien. Sans opérateur, rien n'est modifié.
        connector.JournalCreated(DateTime.UtcNow);
        var (code, output) = await EndRecoveryAsync(client, "\n");
        Assert.Contains($"  {restored.Id} RESTART QUEUED : UNKNOWN {Interventions.JournalReset}", output);
        Assert.Equal((1, true), (code, output.Contains("Opérateur requis")));
        await Unchanged();

        // Connecteur injoignable : rien n'est modifié, le mode reste posé ; perdu, --force rend l'issue invérifiable.
        await connector.DisposeAsync();
        (code, output) = await EndRecoveryAsync(client);
        Assert.Equal((1, true), (code, output.Contains("Journal du connecteur injoignable pour 1 intervention(s) : rien n'est modifié")));
        await Unchanged();
        (code, output) = await EndRecoveryAsync(client, force: true);
        connector = await ConnectorHost.StartAsync(docker, [web.Id, homeops.Id], restarted: connector);
        Assert.Equal(0, code);
        var unverified = await ReloadAsync(restored.Id);
        Assert.Equal((InterventionState.Unknown, "RESULT_UNVERIFIED"), (unverified.State, unverified.ResultCode));
        Assert.Empty(docker.Actions);
    }
}
