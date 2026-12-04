using HomeOps.Connector;
using HomeOps.Connector.Tests;
using HomeOps.Data;
using HomeOps.Data.Docker;
using HomeOps.Data.Tests;
using HomeOps.Worker.Docker;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;

namespace HomeOps.Worker.Tests;

/// <summary>
/// REC18 à REC20 (worker) : interventions envoyées au vrai connecteur en mTLS, devant un faux Docker ; refus, connecteur
/// injoignable ou absent, réponse perdue relue dans le journal sans seconde exécution, worker arrêté avant ou après l'envoi,
/// connecteur redémarré. Le temps écoulé depuis l'envoi est simulé en reculant sa date. Un résultat Docker ne touche jamais
/// aux incidents (REQ-D11).
/// </summary>
public sealed partial class InterventionTests(PostgresFixture pg) : IClassFixture<PostgresFixture>, IAsyncLifetime
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private FakeDocker docker = null!;
    private ConnectorHost connector = null!;
    private FakeContainer web = null!, homeops = null!, outside = null!;
    private string connectionString = null!;

    public async ValueTask InitializeAsync()
    {
        docker = await FakeDocker.StartAsync();
        web = docker.Add();
        homeops = docker.Add(c => c.Labels["homeops.component"] = "web");
        outside = docker.Add();
        connector = await ConnectorHost.StartAsync(docker, [web.Id, homeops.Id]);
        connectionString = await pg.CreateDatabaseAsync("i" + Guid.NewGuid().ToString("N"));
        await PostgresFixture.MigrateAsync(connectionString);
    }

    public async ValueTask DisposeAsync()
    {
        await connector.DisposeAsync();
        await docker.DisposeAsync();
    }

    private HomeOpsDbContext Db() => PostgresFixture.Context(connectionString);

    private ConnectorClient Client(TimeSpan? commandTimeout = null) => new(DockerTests.Settings(connector), commandTimeout);

    /// <summary>Service associé au conteneur, sur le connecteur du worker sauf mention contraire.</summary>
    private async Task<Guid> ServiceAsync(ConnectorClient client, FakeContainer container, string? connectorId = null)
    {
        await using var db = Db();
        var name = Guid.NewGuid().ToString("N")[..20];
        var service = new Service { Id = Guid.CreateVersion7(), Name = name, NormalizedName = name.ToUpperInvariant(), Address = "lab.lan" };
        db.Services.Add(service);
        db.DockerAssociations.Add(new DockerAssociation
        {
            Id = Guid.CreateVersion7(), ServiceId = service.Id, ConnectorId = connectorId ?? client.Id!, ContainerId = container.Id, Revision = 1,
            ActiveFrom = DateTimeOffset.UtcNow, LastState = DockerState.Running, LastObservedAt = DateTimeOffset.UtcNow.AddMinutes(-1),
        });
        await db.SaveChangesAsync(Ct);
        return service.Id;
    }

    /// <summary>Mise en file comme par le Web, l'arrêt protégé par une suspension.</summary>
    private async Task<Intervention> EnqueueAsync(Guid serviceId, InterventionAction action)
    {
        await using var db = Db();
        await using var tx = await db.Database.BeginTransactionAsync(Ct);
        var (outcome, intervention) = await db.EnqueueAsync(serviceId, new InterventionRequest(action, 1, Guid.NewGuid(),
            action == InterventionAction.Stop ? ProtectionMode.Suspended : null), DateTimeOffset.UtcNow, Ct);
        Assert.Equal(InterventionOutcome.Queued, outcome);
        await db.SaveChangesAsync(Ct);
        await tx.CommitAsync(Ct);
        return intervention!;
    }

    private async Task RunAsync(ConnectorClient client)
    {
        await using var db = Db();
        await new InterventionDispatcher(DockerTests.NoScopes, client, TimeProvider.System, NullLogger<InterventionDispatcher>.Instance)
            .RunAsync(db, Ct);
    }

    private async Task<Intervention> ReloadAsync(Guid id)
    {
        await using var db = Db();
        return await db.Interventions.AsNoTracking().SingleAsync(i => i.Id == id, Ct);
    }

    /// <summary>Intervention réclamée par le worker il y a <paramref name="age"/>, sans résultat écrit (worker arrêté ou réponse perdue).</summary>
    private async Task SentAsync(Guid id, TimeSpan age)
    {
        await using var db = Db();
        await db.Interventions.Where(i => i.Id == id).ExecuteUpdateAsync(u => u
            .SetProperty(i => i.State, InterventionState.Running).SetProperty(i => i.DispatchedAt, DateTimeOffset.UtcNow - age), Ct);
    }

    [Fact]
    public async Task A_queued_command_is_sent_once_and_its_result_recorded_without_closing_the_incident()
    {
        using var client = Client();
        var service = await ServiceAsync(client, web);
        await using (var db = Db())
        {
            var probe = new Probe
            {
                Id = Guid.NewGuid(), ServiceId = service, Name = "Accueil", Type = ProbeType.Http, Target = "https://192.0.2.10/",
                ExpectedStatus = 200, IntervalSeconds = 60, TimeoutSeconds = 5, FailThreshold = 3, SuccessThreshold = 2,
            };
            db.AddRange(probe, new Incident
            {
                Id = Guid.NewGuid(), ProbeId = probe.Id, ProbeRevision = 1, TargetSnapshot = probe.Target, TypeSnapshot = ProbeType.Http,
                Status = IncidentStatus.Open, FirstFailureAt = DateTimeOffset.UtcNow.AddMinutes(-3), OpenedAt = DateTimeOffset.UtcNow.AddMinutes(-1),
            });
            await db.SaveChangesAsync(Ct);
        }
        var restart = await EnqueueAsync(service, InterventionAction.Restart);

        await RunAsync(client);
        await RunAsync(client); // déjà terminée : rien n'est renvoyé

        var done = await ReloadAsync(restart.Id);
        Assert.Equal((InterventionState.Succeeded, (string?)null), (done.State, done.ResultCode));
        Assert.True(done.RequestedAt <= done.DispatchedAt && done.DispatchedAt <= done.CompletedAt);
        Assert.StartsWith($"restart {web.Id}", Assert.Single(docker.Actions));

        var stop = await EnqueueAsync(service, InterventionAction.Stop);
        await RunAsync(client);

        Assert.Equal(InterventionState.Succeeded, (await ReloadAsync(stop.Id)).State);
        Assert.Equal(2, docker.Actions.Count);
        await using var check = Db();
        var link = await check.DockerAssociations.AsNoTracking().SingleAsync(Ct);
        Assert.Equal(DockerState.Exited, link.LastState); // état observé par le connecteur après l'arrêt
        Assert.True(link.LastObservedAt > done.CompletedAt);
        Assert.Equal(ServiceMode.Suspended, await check.Services.Where(s => s.Id == service).Select(s => s.Mode).SingleAsync(Ct));
        Assert.Equal(IncidentStatus.Open, await check.Incidents.Select(i => i.Status).SingleAsync(Ct)); // REQ-D11
    }

    [Fact]
    public async Task Refused_or_unsent_commands_fail_with_a_clean_code_and_are_never_retried()
    {
        using var client = Client();
        using var unconfigured = new ConnectorClient(ConnectorSettings.From(new ConfigurationBuilder().Build()));
        var refused = new (Guid Id, string Code)[]
        {
            ((await EnqueueAsync(await ServiceAsync(client, outside), InterventionAction.Start)).Id, "CONTAINER_NOT_ALLOWED"),
            ((await EnqueueAsync(await ServiceAsync(client, homeops), InterventionAction.Restart)).Id, "CONTAINER_PROTECTED"),
            ((await EnqueueAsync(await ServiceAsync(client, web, "https://autre-connecteur:8443"), InterventionAction.Start)).Id, "CONNECTOR_MISMATCH"),
        };
        await RunAsync(client);

        var service = await ServiceAsync(client, web);
        docker.Respond = (_, _) => Task.FromResult(500);
        var dockerError = await EnqueueAsync(service, InterventionAction.Restart);
        await RunAsync(client);
        docker.Respond = null;
        var notConfigured = await EnqueueAsync(service, InterventionAction.Start);
        await RunAsync(unconfigured);
        await connector.DisposeAsync();
        var unreachable = await EnqueueAsync(service, InterventionAction.Start);
        await RunAsync(client);
        connector = await ConnectorHost.StartAsync(docker, [web.Id, homeops.Id], restarted: connector);
        await RunAsync(client);

        foreach (var (id, code) in refused.Append((dockerError.Id, "DOCKER_ERROR")).Append((notConfigured.Id, Associations.NotConfigured))
            .Append((unreachable.Id, "CONNECTOR_UNREACHABLE")))
        {
            var failed = await ReloadAsync(id);
            Assert.Equal((InterventionState.Failed, code), (failed.State, failed.ResultCode));
            Assert.NotNull(failed.CompletedAt);
        }
        Assert.StartsWith($"restart {web.Id}", Assert.Single(docker.Actions)); // seule la commande refusée par Docker l'a atteint
    }

    [Fact]
    public async Task A_failed_stop_keeps_its_protection_and_a_later_start_leaves_it_in_place()
    {
        using var client = Client();
        var service = await ServiceAsync(client, web);
        docker.Respond = (_, _) => Task.FromResult(500);
        var stop = await EnqueueAsync(service, InterventionAction.Stop);
        await RunAsync(client);
        docker.Respond = null;

        var failed = await ReloadAsync(stop.Id);
        Assert.Equal((InterventionState.Failed, "DOCKER_ERROR"), (failed.State, failed.ResultCode));
        await using (var db = Db())
            Assert.Equal(ServiceMode.Suspended, await db.Services.Where(s => s.Id == service).Select(s => s.Mode).SingleAsync(Ct)); // REQ-D05

        // Démarrage suivant : exécuté (cible déjà en marche), la suspension reste ; seul l'administrateur la lève (REQ-D06).
        var start = await EnqueueAsync(service, InterventionAction.Start);
        await RunAsync(client);

        Assert.Equal(InterventionState.Succeeded, (await ReloadAsync(start.Id)).State);
        await using var check = Db();
        Assert.Equal(ServiceMode.Suspended, await check.Services.Where(s => s.Id == service).Select(s => s.Mode).SingleAsync(Ct));
        Assert.Equal([$"stop {web.Id}", $"start {web.Id}"], docker.Actions.Select(a => a.Split('?')[0]));
    }

    [Fact]
    public async Task A_lost_response_is_read_back_from_the_journal_without_a_second_execution()
    {
        using var client = Client(commandTimeout: TimeSpan.FromSeconds(2));
        Assert.Equal(ReadingOutcome.Allowed, (await client.ReadAsync(web.Id, Ct)).Outcome); // connexion mTLS déjà établie
        var release = new TaskCompletionSource();
        docker.Respond = async (container, _) =>
        {
            await release.Task;
            container.State = "running";
            return 204;
        };
        var restart = await EnqueueAsync(await ServiceAsync(client, web), InterventionAction.Restart);

        await RunAsync(client); // Docker atteint, puis délai du worker dépassé : issue inconnue, l'intervention reste en cours
        Assert.StartsWith($"restart {web.Id}", Assert.Single(docker.Actions));
        var pending = await ReloadAsync(restart.Id);
        Assert.Equal((InterventionState.Running, (DateTimeOffset?)null), (pending.State, pending.CompletedAt));
        await RunAsync(client); // trop tôt pour relire le journal, et jamais de second envoi
        Assert.Equal(InterventionState.Running, (await ReloadAsync(restart.Id)).State);

        release.SetResult();
        var started = TimeProvider.System.GetTimestamp();
        while ((await client.FindAsync(restart, Ct)).Status != CommandStatus.Done && TimeProvider.System.GetElapsedTime(started) < TimeSpan.FromSeconds(10))
            await Task.Delay(100, Ct);
        await SentAsync(restart.Id, InterventionDispatcher.ReconcileAfter + TimeSpan.FromSeconds(1));
        await RunAsync(client);

        var done = await ReloadAsync(restart.Id);
        Assert.Equal((InterventionState.Succeeded, (string?)null), (done.State, done.ResultCode));
        Assert.StartsWith($"restart {web.Id}", Assert.Single(docker.Actions));
    }

    [Fact]
    public async Task After_a_worker_stop_the_journal_decides_and_nothing_is_sent_again()
    {
        using var client = Client();
        var service = await ServiceAsync(client, web);

        // Arrêté avant l'envoi : absente du journal, elle n'est déclarée non reçue qu'après le délai de journalisation.
        var unsent = await EnqueueAsync(service, InterventionAction.Restart);
        await SentAsync(unsent.Id, TimeSpan.FromMinutes(1));
        await RunAsync(client);
        Assert.Equal(InterventionState.Running, (await ReloadAsync(unsent.Id)).State);
        await SentAsync(unsent.Id, InterventionDispatcher.NotReceivedAfter + TimeSpan.FromSeconds(1));
        await RunAsync(client);
        var notReceived = await ReloadAsync(unsent.Id);
        Assert.Equal((InterventionState.Failed, "OPERATION_NOT_RECEIVED"), (notReceived.State, notReceived.ResultCode));

        // Arrêté après l'envoi : le connecteur a exécuté, le worker n'a rien écrit ; le journal donne le résultat.
        var sent = await EnqueueAsync(service, InterventionAction.Stop);
        await SentAsync(sent.Id, InterventionDispatcher.ReconcileAfter + TimeSpan.FromSeconds(1));
        Assert.Equal(CommandStatus.Done, (await client.SubmitAsync(sent, Ct)).Status);
        await RunAsync(client);
        Assert.Equal(InterventionState.Succeeded, (await ReloadAsync(sent.Id)).State);

        // En file pendant l'arrêt du worker : close sans envoi à la reprise, jamais exécutée à retardement. Une commande
        // acceptée par le Web (worker réputé vivant) a toujours le temps de partir avant cette échéance.
        Assert.True(Interventions.QueueTimeout > WorkerHealth.MaxAge);
        var stale = await EnqueueAsync(service, InterventionAction.Start);
        await using (var db = Db())
            await db.Interventions.Where(i => i.Id == stale.Id).ExecuteUpdateAsync(u => u
                .SetProperty(i => i.RequestedAt, DateTimeOffset.UtcNow - Interventions.QueueTimeout - TimeSpan.FromSeconds(1)), Ct);
        await RunAsync(client);
        var expired = await ReloadAsync(stale.Id);
        Assert.Equal((InterventionState.Failed, Associations.Expired, (DateTimeOffset?)null), (expired.State, expired.ResultCode, expired.DispatchedAt));

        // Envoyée à un autre connecteur (configuration changée depuis) : absente de ce journal-ci, elle n'est jamais déclarée
        // non reçue ; son issue reste invérifiable, UNKNOWN passé le délai.
        var moved = await EnqueueAsync(await ServiceAsync(client, web, "https://ancien-connecteur:8443"), InterventionAction.Restart);
        await SentAsync(moved.Id, InterventionDispatcher.NotReceivedAfter + TimeSpan.FromSeconds(1));
        await RunAsync(client);
        Assert.Equal(InterventionState.Running, (await ReloadAsync(moved.Id)).State);
        await SentAsync(moved.Id, InterventionDispatcher.GiveUpAfter + TimeSpan.FromSeconds(1));
        await RunAsync(client);
        var unverified = await ReloadAsync(moved.Id);
        Assert.Equal((InterventionState.Unknown, "RESULT_UNVERIFIED"), (unverified.State, unverified.ResultCode));

        // Journal du connecteur recréé depuis la demande (volume perdu) : l'absence ne prouve plus la non-réception (§19.1),
        // issue invérifiable sans attendre.
        var lost = await EnqueueAsync(await ServiceAsync(client, docker.Add()), InterventionAction.Restart);
        await SentAsync(lost.Id, InterventionDispatcher.NotReceivedAfter + TimeSpan.FromSeconds(1));
        connector.JournalCreated(DateTime.UtcNow);
        await RunAsync(client);
        var reset = await ReloadAsync(lost.Id);
        Assert.Equal((InterventionState.Unknown, Interventions.JournalReset), (reset.State, reset.ResultCode));

        Assert.StartsWith($"stop {web.Id}", Assert.Single(docker.Actions));
    }

    [Fact]
    public async Task A_connector_restart_or_silence_leaves_the_result_unknown_and_the_container_blocked()
    {
        using var client = Client();
        var service = await ServiceAsync(client, web);

        // Connecteur arrêté entre sa journalisation et le résultat de Docker : à sa reprise, l'opération est UNKNOWN.
        var interrupted = await EnqueueAsync(service, InterventionAction.Restart);
        await SentAsync(interrupted.Id, InterventionDispatcher.ReconcileAfter + TimeSpan.FromSeconds(1));
        Assert.Equal(StartResult.Started, connector.App.Services.GetRequiredService<Journal>().TryStart(new Operation(interrupted.Id, web.Id,
            "restart", Convert.ToHexStringLower(interrupted.RequestHash), "RUNNING", null, null, DateTime.UtcNow, null)));
        await connector.DisposeAsync();
        connector = await ConnectorHost.StartAsync(docker, [web.Id, homeops.Id], restarted: connector);
        await RunAsync(client);

        var unknown = await ReloadAsync(interrupted.Id);
        Assert.Equal((InterventionState.Unknown, "CONNECTOR_INTERRUPTED", (DateTimeOffset?)null), (unknown.State, unknown.ResultCode, unknown.CompletedAt));
        Assert.Empty(docker.Actions);

        // Journal injoignable : l'issue reste à relire, puis devient UNKNOWN passé le délai ; le conteneur reste bloqué (REQ-D10).
        await using (var db = Db())
            await db.Interventions.Where(i => i.Id == interrupted.Id).ExecuteUpdateAsync(u => u
                .SetProperty(i => i.LockReleasedAt, DateTimeOffset.UtcNow).SetProperty(i => i.LockReleaseReason, "Vérifié dans Docker")
                .SetProperty(i => i.VerifiedBy, "test"), Ct);
        var silent = await EnqueueAsync(service, InterventionAction.Start);
        await SentAsync(silent.Id, TimeSpan.FromMinutes(4));
        await connector.DisposeAsync();
        await RunAsync(client);
        Assert.Equal(InterventionState.Running, (await ReloadAsync(silent.Id)).State);
        await SentAsync(silent.Id, InterventionDispatcher.GiveUpAfter + TimeSpan.FromSeconds(1));
        await RunAsync(client);
        connector = await ConnectorHost.StartAsync(docker, [web.Id, homeops.Id], restarted: connector);

        var unverified = await ReloadAsync(silent.Id);
        Assert.Equal((InterventionState.Unknown, "RESULT_UNVERIFIED"), (unverified.State, unverified.ResultCode));
        await using var check = Db();
        Assert.True(await check.Interventions.Blocking().AnyAsync(i => i.Id == silent.Id, Ct));
        Assert.Empty(docker.Actions);
    }
}
