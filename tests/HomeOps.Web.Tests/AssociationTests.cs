using System.Net;
using HomeOps.Data;
using HomeOps.Data.Docker;
using HomeOps.Data.Tests;
using Microsoft.EntityFrameworkCore;

namespace HomeOps.Web.Tests;

/// <summary>
/// REC17 (Web) : association d'un conteneur par son identifiant complet, vérifié par le worker ; refus du connecteur,
/// conflits, historique des liaisons et indisponibilité de la vérification.
/// </summary>
public sealed class AssociationTests(PostgresFixture pg) : IClassFixture<PostgresFixture>
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;
    private static readonly string Allowed = new('a', 64), Other = new('e', 64), NotAllowed = new('b', 64), Protected = new('c', 64),
        Missing = new('d', 64), Unreachable = new('f', 64);

    /// <summary>Réponses du connecteur telles que le worker les écrit, par conteneur ; autorisés aussi : 000…, 111…, etc.</summary>
    private static FakeWorker.Reply? Connector(string containerId) => containerId switch
    {
        _ when containerId == Allowed || containerId == Other || char.IsAsciiDigit(containerId[0]) =>
            new(ContainerCheckState.Done, Observed: DockerState.Running),
        _ when containerId == NotAllowed => new(ContainerCheckState.Done, "CONTAINER_NOT_ALLOWED"),
        _ when containerId == Protected => new(ContainerCheckState.Done, "CONTAINER_PROTECTED"),
        _ when containerId == Missing => new(ContainerCheckState.Done, "CONTAINER_NOT_FOUND"),
        _ when containerId == Unreachable => new(ContainerCheckState.Failed, "CONNECTOR_UNREACHABLE"),
        _ => null,
    };

    private static Task<HttpResponseMessage> AssociateAsync(HttpClient admin, Guid serviceId, string containerId, int revision) =>
        admin.PostFormAsync($"/services/{serviceId}/docker",
            new() { ["containerId"] = containerId, ["associationRevision"] = revision.ToString() }, tokenPage: $"/services/{serviceId}");

    [Fact]
    public async Task An_allowed_container_is_associated_then_replaced_with_the_previous_link_kept_in_history()
    {
        var (app, admin) = await InventoryTests.AdminAsync(pg);
        await using var _ = app;
        await using var worker = await FakeWorker.StartAsync(app, Connector);
        var id = await InventoryTests.ServiceAsync(admin, "Jellyfin");
        await using var db = app.Db();

        Assert.Contains("Aucun conteneur associé", await (await admin.GetAsync($"/services/{id}", Ct)).TextAsync());
        var associated = await AssociateAsync(admin, id, $"  {Allowed.ToUpperInvariant()} ", 0); // copié avec espaces et majuscules

        Assert.Equal($"/services/{id}?docker=associated", associated.Location());
        var page = await (await admin.GetAsync(associated.Location(), Ct)).TextAsync();
        Assert.Contains("Conteneur associé : son état est relevé toutes les 30 secondes.", page);
        Assert.Contains("En marche", page);
        Assert.Contains($"title=\"{Allowed}\">{Allowed[..12]}</code>", page);
        var first = await db.DockerAssociations.AsNoTracking().SingleAsync(Ct);
        Assert.Equal((FakeWorker.Connector, Allowed, 1, DockerState.Running, (DateTimeOffset?)null),
            (first.ConnectorId, first.ContainerId, first.Revision, first.LastState, first.InactiveAt));
        Assert.NotNull(first.LastObservedAt);

        Assert.Equal($"/services/{id}?docker=associated", (await AssociateAsync(admin, id, Other, 1)).Location());
        var links = await db.DockerAssociations.AsNoTracking().OrderBy(a => a.Revision).ToListAsync(Ct);
        Assert.Equal([(Allowed, 1, false), (Other, 2, true)], links.Select(a => (a.ContainerId, a.Revision, a.InactiveAt is null)));
        Assert.Equal(links[1].ActiveFrom, links[0].InactiveAt);

        var unchanged = await AssociateAsync(admin, id, Other, 2);
        Assert.Contains("Ce conteneur est déjà associé à ce service.", await (await admin.GetAsync(unchanged.Location(), Ct)).TextAsync());
        var stale = await AssociateAsync(admin, id, Allowed, 1); // formulaire affiché avant le changement
        Assert.Equal(HttpStatusCode.Conflict, stale.StatusCode);
        Assert.Contains("Le conteneur associé a changé entre-temps", await stale.TextAsync());
        Assert.Equal(2, await db.DockerAssociations.CountAsync(Ct));
        Assert.Equal(2, await db.AuditEvents.CountAsync(e => e.Action == "docker.associate" && e.Outcome == AuditOutcome.Success && e.TargetId == id, Ct));
    }

    [Theory]
    [InlineData('b', "n'est pas dans la liste des conteneurs autorisés")]
    [InlineData('c', "fait partie de HomeOps")]
    [InlineData('d', "Aucun conteneur ne porte cet identifiant")]
    public async Task A_container_refused_by_the_connector_is_rejected_with_its_reason_and_audited(char digit, string reason)
    {
        var (app, admin) = await InventoryTests.AdminAsync(pg);
        await using var _ = app;
        await using var worker = await FakeWorker.StartAsync(app, Connector);
        var id = await InventoryTests.ServiceAsync(admin, "Plex");

        var refused = await AssociateAsync(admin, id, new string(digit, 64), 0);

        Assert.Equal(HttpStatusCode.UnprocessableEntity, refused.StatusCode);
        var page = await refused.TextAsync();
        Assert.Contains(reason, page);
        Assert.Contains("aria-invalid=\"true\"", page);
        Assert.Contains("<details class=\"docker-form\" open", page);
        await using var db = app.Db();
        Assert.False(await db.DockerAssociations.AnyAsync(Ct));
        Assert.Equal(AuditOutcome.Denied, await db.AuditEvents.Where(e => e.Action == "docker.associate").Select(e => e.Outcome).SingleAsync(Ct));
    }

    [Theory]
    [InlineData("aaaaaaaaaaaa")] // identifiant court affiché par docker ps
    [InlineData("plex")]
    [InlineData("")]
    public async Task Only_a_full_identifier_is_sent_for_verification(string input)
    {
        var (app, admin) = await InventoryTests.AdminAsync(pg);
        await using var _ = app;
        await using var worker = await FakeWorker.StartAsync(app, Connector);
        var id = await InventoryTests.ServiceAsync(admin, "Plex");

        var refused = await AssociateAsync(admin, id, input, 0);

        Assert.Equal(HttpStatusCode.BadRequest, refused.StatusCode); // syntaxe (spec §13) ; 422 reste au refus du connecteur
        Assert.Contains("64 caractères hexadécimaux", await refused.TextAsync());
        await using var db = app.Db();
        Assert.False(await db.ContainerChecks.AnyAsync(Ct));
    }

    [Fact]
    public async Task Without_an_answer_from_the_worker_or_the_connector_nothing_is_associated()
    {
        var (app, admin) = await InventoryTests.AdminAsync(pg);
        await using var _ = app;
        var id = await InventoryTests.ServiceAsync(admin, "Plex");
        await using var db = app.Db();

        var asleep = await AssociateAsync(admin, id, Allowed, 0);
        Assert.Equal(HttpStatusCode.ServiceUnavailable, asleep.StatusCode);
        Assert.Contains("le worker ne répond pas", await asleep.TextAsync());
        Assert.False(await db.ContainerChecks.AnyAsync(Ct));

        await using (await FakeWorker.StartAsync(app, Connector))
        {
            var unreachable = await AssociateAsync(admin, id, Unreachable, 0);
            Assert.Equal(HttpStatusCode.ServiceUnavailable, unreachable.StatusCode);
            Assert.Contains("le connecteur Docker n'a pas répondu", await unreachable.TextAsync());
        }
        await using (await FakeWorker.StartAsync(app, _ => new(ContainerCheckState.Failed, "CONNECTOR_NOT_CONFIGURED")))
            Assert.Contains("aucun connecteur Docker n'est configuré", await (await AssociateAsync(admin, id, Allowed, 0)).TextAsync());

        // Worker vivant qui ne répond pas : la demande est close à la fin de l'attente, sans liaison.
        await using (await FakeWorker.StartAsync(app, _ => null))
        {
            var started = TimeProvider.System.GetTimestamp();
            var silent = await AssociateAsync(admin, id, Allowed, 0);
            Assert.Equal(HttpStatusCode.ServiceUnavailable, silent.StatusCode);
            Assert.Contains("le worker n'a pas traité la demande à temps", await silent.TextAsync());
            Assert.InRange(TimeProvider.System.GetElapsedTime(started), Associations.Wait, Associations.Wait + TimeSpan.FromSeconds(5));
        }
        var last = await db.ContainerChecks.AsNoTracking().OrderByDescending(c => c.RequestedAt).FirstAsync(Ct);
        Assert.Equal((ContainerCheckState.Failed, Associations.Expired), (last.State, last.ResultCode));
        Assert.False(await db.DockerAssociations.AnyAsync(Ct));
    }

    [Fact]
    public async Task A_container_held_elsewhere_or_blocked_by_an_operation_is_refused()
    {
        var (app, admin) = await InventoryTests.AdminAsync(pg);
        await using var _ = app;
        await using var worker = await FakeWorker.StartAsync(app, Connector);
        var nas = await InventoryTests.ServiceAsync(admin, "NAS");
        var plex = await InventoryTests.ServiceAsync(admin, "Plex");
        Assert.Equal($"/services/{nas}?docker=associated", (await AssociateAsync(admin, nas, Allowed, 0)).Location());

        var taken = await AssociateAsync(admin, plex, Allowed, 0);
        Assert.Equal(HttpStatusCode.Conflict, taken.StatusCode);
        Assert.Contains("Ce conteneur est déjà associé au service « NAS ».", await taken.TextAsync());

        await using var db = app.Db();
        async Task QueueAsync(DockerAssociation link)
        {
            db.Interventions.Add(new Intervention
            {
                Id = Guid.NewGuid(), AssociationId = link.Id, ConnectorId = link.ConnectorId, ContainerId = link.ContainerId,
                IdempotencyKey = Guid.NewGuid(), RequestHash = new byte[32], Action = InterventionAction.Start,
                State = InterventionState.Queued, RequestedAt = DateTimeOffset.UtcNow,
            });
            await db.SaveChangesAsync(Ct);
        }
        async Task BusyAsync(Guid service, string container, int revision)
        {
            var busy = await AssociateAsync(admin, service, container, revision);
            Assert.Equal(HttpStatusCode.Conflict, busy.StatusCode);
            Assert.Contains("une opération Docker est en cours ou indéterminée", await busy.TextAsync());
        }

        // Opération en file sur le conteneur actuel de NAS : impossible d'en changer.
        await QueueAsync(await db.DockerAssociations.AsNoTracking().SingleAsync(Ct));
        await BusyAsync(nas, Other, 1);

        // Opération restée en file sur le conteneur d'une ancienne liaison de Jellyfin : il ne peut être repris ailleurs
        // tant qu'elle bloque, même sans liaison active (spec §10.5).
        var jellyfin = await InventoryTests.ServiceAsync(admin, "Jellyfin");
        var history = new DockerAssociation
        {
            Id = Guid.NewGuid(), ServiceId = jellyfin, ConnectorId = FakeWorker.Connector, ContainerId = Other, Revision = 1,
            ActiveFrom = DateTimeOffset.UtcNow.AddDays(-1), InactiveAt = DateTimeOffset.UtcNow.AddHours(-1),
        };
        db.DockerAssociations.Add(history);
        await QueueAsync(history);
        await BusyAsync(plex, Other, 0);
        Assert.Equal(1, await db.DockerAssociations.CountAsync(a => a.InactiveAt == null, Ct));
    }

    [Fact]
    public async Task Two_services_racing_for_one_container_get_a_single_link()
    {
        var (app, admin) = await InventoryTests.AdminAsync(pg);
        await using var _ = app;
        await using var worker = await FakeWorker.StartAsync(app, Connector);
        var nas = await InventoryTests.ServiceAsync(admin, "NAS");
        var plex = await InventoryTests.ServiceAsync(admin, "Plex");

        var responses = await Task.WhenAll(AssociateAsync(admin, nas, Allowed, 0), AssociateAsync(admin, plex, Allowed, 0));

        Assert.Equal([HttpStatusCode.Redirect, HttpStatusCode.Conflict], responses.Select(r => r.StatusCode).Order());
        Assert.Contains("Ce conteneur est déjà associé", await responses.Single(r => r.StatusCode == HttpStatusCode.Conflict).TextAsync());
        await using var db = app.Db();
        Assert.Equal(1, await db.DockerAssociations.CountAsync(Ct));
    }

    [Fact]
    public async Task A_double_submit_associates_the_container_once()
    {
        var (app, admin) = await InventoryTests.AdminAsync(pg);
        await using var _ = app;
        await using var worker = await FakeWorker.StartAsync(app, Connector);
        var services = new List<(Guid Id, string Container)>();
        for (var i = 0; i < 5; i++)
            services.Add((await InventoryTests.ServiceAsync(admin, $"Service {i}"), i.ToString("x2").PadRight(64, '0')));

        // Chaque formulaire envoyé deux fois, tous vérifiés ensemble : le second envoi trouve le conteneur déjà associé, sans
        // conflit, et la première liaison n'est pas remplacée par elle-même, même quand le service n'avait aucune liaison.
        var responses = await Task.WhenAll(services.SelectMany(s => new[] { s, s }).Select(s => AssociateAsync(admin, s.Id, s.Container, 0)));

        await using var db = app.Db();
        foreach (var (id, container) in services)
        {
            Assert.Equal([$"/services/{id}?docker=associated", $"/services/{id}?docker=unchanged"],
                responses.Select(r => r.Location()).Where(l => l?.StartsWith($"/services/{id}?", StringComparison.Ordinal) == true).Order());
            var link = await db.DockerAssociations.AsNoTracking().SingleAsync(a => a.ServiceId == id, Ct);
            Assert.Equal((container, 1), (link.ContainerId, link.Revision));
        }
    }

    [Fact]
    public async Task A_second_association_waits_for_the_first_even_without_a_link_to_lock()
    {
        var (app, admin) = await InventoryTests.AdminAsync(pg);
        await using var _ = app;
        var id = await InventoryTests.ServiceAsync(admin, "Plex");
        var check = new ContainerCheck
        {
            Id = Guid.NewGuid(), ContainerId = Allowed, RequestedAt = DateTimeOffset.UtcNow, State = ContainerCheckState.Done,
            ConnectorId = FakeWorker.Connector, ObservedState = DockerState.Running, ObservedAt = DateTimeOffset.UtcNow,
        };
        await using var first = app.Db();
        await using var second = app.Db();
        await using var tx = await first.Database.BeginTransactionAsync(Ct);
        Assert.Equal(AssociationOutcome.Associated, (await first.AssociateAsync(id, 0, check, DateTimeOffset.UtcNow, Ct)).Outcome);
        await first.SaveChangesAsync(Ct);

        // Le service n'a encore aucune liaison : sans verrou sur sa ligne, la seconde transaction lirait l'état d'avant la
        // première et pourrait remplacer sa liaison sans voir la nouvelle révision.
        var waiting = Task.Run(async () =>
        {
            await using var tx2 = await second.Database.BeginTransactionAsync(Ct);
            return (await second.AssociateAsync(id, 0, check, DateTimeOffset.UtcNow, Ct)).Outcome;
        }, Ct);
        await Task.Delay(500, Ct);
        Assert.False(waiting.IsCompleted);

        await tx.CommitAsync(Ct);
        Assert.Equal(AssociationOutcome.Unchanged, await waiting);
    }

    [Fact]
    public async Task A_change_made_during_the_verification_is_detected_before_saving()
    {
        var (app, admin) = await InventoryTests.AdminAsync(pg);
        await using var _ = app;
        var release = new TaskCompletionSource();
        await using var worker = await FakeWorker.StartAsync(app, c => c == Other && !release.Task.IsCompleted ? null : Connector(c));
        var id = await InventoryTests.ServiceAsync(admin, "Plex");
        await using var db = app.Db();

        // Formulaire envoyé à la révision 0, en attente de la vérification ; entre-temps, un autre onglet associe un conteneur.
        var pending = AssociateAsync(admin, id, Other, 0);
        while (!await db.ContainerChecks.AnyAsync(c => c.ContainerId == Other, Ct))
            await Task.Delay(20, Ct);
        Assert.Equal($"/services/{id}?docker=associated", (await AssociateAsync(admin, id, Allowed, 0)).Location());
        release.SetResult();

        var stale = await pending;
        Assert.Equal(HttpStatusCode.Conflict, stale.StatusCode);
        Assert.Contains("Le conteneur associé a changé entre-temps", await stale.TextAsync());
        var link = await db.DockerAssociations.AsNoTracking().SingleAsync(Ct);
        Assert.Equal((Allowed, 1), (link.ContainerId, link.Revision));
    }

    [Fact]
    public async Task A_state_no_longer_read_is_not_shown_as_current()
    {
        var (app, admin) = await InventoryTests.AdminAsync(pg);
        await using var _ = app;
        var id = await InventoryTests.ServiceAsync(admin, "Plex");
        await using var db = app.Db();
        var link = new DockerAssociation
        {
            Id = Guid.NewGuid(), ServiceId = id, ConnectorId = FakeWorker.Connector, ContainerId = Allowed, Revision = 1,
            ActiveFrom = DateTimeOffset.UtcNow.AddHours(-4), LastState = DockerState.Running, LastObservedAt = DateTimeOffset.UtcNow.AddSeconds(-50),
        };
        db.DockerAssociations.Add(link);
        await db.SaveChangesAsync(Ct);

        var fresh = await (await admin.GetAsync($"/services/{id}", Ct)).TextAsync();
        Assert.Contains("<span class=\"badge badge-up\">En marche</span>", fresh);
        Assert.DoesNotContain("Relevé interrompu", fresh);

        // Worker arrêté : plus aucun relevé depuis 3 h, au-delà de 2 × 30 s + 5 s.
        await db.DockerAssociations.Where(a => a.Id == link.Id)
            .ExecuteUpdateAsync(u => u.SetProperty(a => a.LastObservedAt, DateTimeOffset.UtcNow.AddHours(-3)), Ct);
        var stale = await (await admin.GetAsync($"/services/{id}", Ct)).TextAsync();
        Assert.Contains("<span class=\"badge badge-unknown\">Inconnu</span>", stale);
        Assert.Contains("dernier état « En marche », relevé il y a 3 h", stale);
        Assert.Contains("Relevé interrompu : le worker ne relève plus l’état de ce conteneur", stale);
        Assert.DoesNotContain("badge-up", stale);
    }

    [Fact]
    public async Task A_container_seen_through_a_moved_connector_can_be_associated_again()
    {
        var (app, admin) = await InventoryTests.AdminAsync(pg);
        await using var _ = app;
        await using var worker = await FakeWorker.StartAsync(app, Connector);
        var id = await InventoryTests.ServiceAsync(admin, "Plex");
        await using var db = app.Db();
        db.DockerAssociations.Add(new DockerAssociation
        {
            Id = Guid.NewGuid(), ServiceId = id, ConnectorId = "https://ancien-hote:8443", ContainerId = Allowed, Revision = 1,
            ActiveFrom = DateTimeOffset.UtcNow.AddDays(-1), LastState = DockerState.Unknown, LastObservedAt = DateTimeOffset.UtcNow,
        });
        await db.SaveChangesAsync(Ct);
        Assert.Contains("État inconnu : le connecteur n’a pas répondu", await (await admin.GetAsync($"/services/{id}", Ct)).TextAsync());

        Assert.Equal($"/services/{id}?docker=associated", (await AssociateAsync(admin, id, Allowed, 1)).Location());

        var active = await db.DockerAssociations.AsNoTracking().SingleAsync(a => a.InactiveAt == null, Ct);
        Assert.Equal((FakeWorker.Connector, 2), (active.ConnectorId, active.Revision));
    }
}

/// <summary>
/// Worker simulé : heartbeat récent et réponse du connecteur choisie par conteneur, écrite comme le vrai worker (seulement
/// sur une demande encore en attente). Sans réponse prévue, la demande reste en attente.
/// </summary>
internal sealed class FakeWorker : IAsyncDisposable
{
    public const string Connector = "https://connector:8443";

    public sealed record Reply(ContainerCheckState State, string? Code = null, DockerState? Observed = null);

    private readonly CancellationTokenSource stop = new();
    private Task loop = Task.CompletedTask;

    public static async Task<FakeWorker> StartAsync(TestApp app, Func<string, Reply?> reply)
    {
        await using (var db = app.Db())
            Assert.True(await db.TryBeatAsync(DateTimeOffset.UtcNow, TimeSpan.Zero, TestContext.Current.CancellationToken));
        var worker = new FakeWorker();
        worker.loop = worker.RunAsync(app, reply);
        return worker;
    }

    private async Task RunAsync(TestApp app, Func<string, Reply?> reply)
    {
        await using var db = app.Db();
        var ct = stop.Token;
        while (!ct.IsCancellationRequested)
        {
            foreach (var check in await db.ContainerChecks.AsNoTracking().Where(c => c.State == ContainerCheckState.Pending).ToListAsync(ct))
                if (reply(check.ContainerId) is { } r)
                    await db.ContainerChecks.Where(c => c.Id == check.Id && c.State == ContainerCheckState.Pending).ExecuteUpdateAsync(u => u
                        .SetProperty(c => c.State, r.State)
                        .SetProperty(c => c.ConnectorId, r.State == ContainerCheckState.Done ? Connector : null)
                        .SetProperty(c => c.ResultCode, r.Code)
                        .SetProperty(c => c.ObservedState, r.Observed)
                        .SetProperty(c => c.ObservedAt, r.Observed == null ? null : DateTimeOffset.UtcNow), ct);
            await Task.Delay(50, ct);
        }
    }

    public async ValueTask DisposeAsync()
    {
        await stop.CancelAsync();
        try
        {
            await loop;
        }
        catch (OperationCanceledException)
        {
        }
        stop.Dispose();
    }
}
