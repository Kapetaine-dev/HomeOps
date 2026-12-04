using System.Net;
using System.Text.Json;
using System.Text.RegularExpressions;
using HomeOps.Data;
using HomeOps.Data.Docker;
using HomeOps.Data.Monitoring;
using HomeOps.Data.Tests;
using Microsoft.EntityFrameworkCore;

namespace HomeOps.Web.Tests;

/// <summary>
/// REC18 à REC20 (Web) : commande confirmée sur le conteneur associé, protection avant l'arrêt, idempotence, révision,
/// concurrence et suivi à l'écran. L'envoi au connecteur et le rapprochement avec son journal sont prouvés côté worker.
/// </summary>
public sealed partial class InterventionTests(PostgresFixture pg) : IClassFixture<PostgresFixture>
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;
    private static readonly string Allowed = new('a', 64), Other = new('e', 64);

    private static FakeWorker.Reply? Connector(string containerId) => new(ContainerCheckState.Done, Observed: DockerState.Running);

    /// <summary>Administrateur, worker simulé et service « Jellyfin » associé au conteneur autorisé (révision 1).</summary>
    private static async Task<(TestApp App, HttpClient Admin, FakeWorker Worker, Guid Service)> SetupAsync(PostgresFixture pg)
    {
        var (app, admin) = await InventoryTests.AdminAsync(pg);
        var worker = await FakeWorker.StartAsync(app, Connector);
        var id = await InventoryTests.ServiceAsync(admin, "Jellyfin");
        Assert.Equal($"/services/{id}?docker=associated", (await AssociateAsync(admin, id, Allowed, 0)).Location());
        return (app, admin, worker, id);
    }

    private static Task<HttpResponseMessage> AssociateAsync(HttpClient admin, Guid id, string containerId, int revision) =>
        admin.PostFormAsync($"/services/{id}/docker", new() { ["containerId"] = containerId, ["associationRevision"] = revision.ToString() },
            tokenPage: $"/services/{id}");

    private static Task<HttpResponseMessage> InterveneAsync(HttpClient admin, Guid id, string action, Guid key, int revision = 1,
        string? protection = null, int? minutes = null, bool confirmed = true)
    {
        var fields = new Dictionary<string, string> { ["action"] = action, ["associationRevision"] = revision.ToString(), ["key"] = key.ToString() };
        if (confirmed)
            fields["confirmed"] = "true";
        if (protection is not null)
            fields["protection"] = protection;
        if (minutes is not null)
            fields["durationMinutes"] = minutes.Value.ToString();
        return admin.PostFormAsync($"/services/{id}/interventions", fields, tokenPage: $"/services/{id}");
    }

    [GeneratedRegex("name=\"key\" value=\"([0-9a-f-]{36})\"")]
    private static partial Regex Key();

    [Fact]
    public async Task A_confirmed_restart_is_queued_once_and_followed_on_screen()
    {
        var (app, admin, worker, id) = await SetupAsync(pg);
        await using var _ = app;
        await using var __ = worker;
        await using var db = app.Db();

        var page = await (await admin.GetAsync($"/services/{id}", Ct)).TextAsync();
        Assert.Contains("Chaque commande nécessite une confirmation.", page);
        Assert.Matches("value=\"start\" class=\"btn btn-quiet btn-sm\"\\s+disabled=\"disabled\">Démarrer<", page); // conteneur en marche
        Assert.Contains("value=\"restart\" class=\"btn btn-quiet btn-sm\">Redémarrer…<", page);

        // Étape de confirmation : action et cible affichées, clé d'idempotence créée à l'affichage (REQ-D03, REQ-D08).
        var confirm = await (await admin.GetAsync($"/services/{id}?confirm=restart", Ct)).TextAsync();
        Assert.Contains($"Redémarrer le conteneur <code class=\"mono\">{Allowed[..12]}</code> du service « Jellyfin » ?", confirm);
        Assert.DoesNotContain("name=\"protection\"", confirm);
        var key = Guid.Parse(Key().Match(confirm).Groups[1].Value);

        var queued = await InterveneAsync(admin, id, "Restart", key);
        Assert.Equal($"/services/{id}?docker=queued", queued.Location());
        Assert.Equal($"/services/{id}?docker=queued", (await InterveneAsync(admin, id, "Restart", key)).Location()); // double envoi
        var intervention = await db.Interventions.AsNoTracking().SingleAsync(Ct);
        var link = await db.DockerAssociations.AsNoTracking().SingleAsync(Ct);
        Assert.Equal((key, InterventionAction.Restart, InterventionState.Queued, (ProtectionMode?)null, link.Id, Allowed),
            (intervention.IdempotencyKey, intervention.Action, intervention.State, intervention.ProtectionSnapshot, intervention.AssociationId, intervention.ContainerId));
        Assert.Equal(Interventions.Hash(link.Id, link.ConnectorId, Allowed, 1, InterventionAction.Restart, null), intervention.RequestHash);
        Assert.Equal(1, await db.AuditEvents.CountAsync(e => e.Action == "docker.intervention" && e.TargetId == intervention.Id
            && e.Outcome == AuditOutcome.Success, Ct)); // REQ-SEC06 : la commande, une seule fois malgré le double envoi

        var followed = await (await admin.GetAsync(queued.Location(), Ct)).TextAsync();
        Assert.Contains("Commande enregistrée : le worker l'envoie au connecteur", followed);
        Assert.Contains("En file", followed);
        Assert.Contains("Redémarrage demandé", followed);
        Assert.Contains($"data-intervention=\"/api/interventions/{intervention.Id}\"", followed);
        Assert.Contains("data-label=\"En file\"", followed);
        Assert.Contains("Nouvelle commande impossible tant qu’une opération Docker est en cours", followed);
        Assert.DoesNotContain("Chaque commande nécessite une confirmation.", followed);
        Assert.DoesNotContain("Confirmer</button>", await (await admin.GetAsync($"/services/{id}?confirm=stop", Ct)).TextAsync());

        // Même clé, autre contenu : conflit sans exécution ; autre clé pendant la file : conteneur occupé.
        var reused = await InterveneAsync(admin, id, "Start", key);
        Assert.Equal(HttpStatusCode.Conflict, reused.StatusCode);
        Assert.Contains("Cette confirmation a déjà servi à une autre commande", await reused.TextAsync());
        var busy = await InterveneAsync(admin, id, "Start", Guid.NewGuid());
        Assert.Equal(HttpStatusCode.Conflict, busy.StatusCode);
        Assert.Contains("une opération Docker est déjà en cours ou indéterminée sur ce conteneur", await busy.TextAsync());
        // Même clé sur un autre service, même action et même révision : un conflit, jamais la commande du premier.
        var plex = await InventoryTests.ServiceAsync(admin, "Plex");
        Assert.Equal($"/services/{plex}?docker=associated", (await AssociateAsync(admin, plex, Other, 0)).Location());
        var elsewhere = await InterveneAsync(admin, plex, "Restart", key);
        Assert.Equal(HttpStatusCode.Conflict, elsewhere.StatusCode);
        Assert.Contains("Cette confirmation a déjà servi à une autre commande", await elsewhere.TextAsync());
        Assert.Equal(1, await db.Interventions.CountAsync(Ct));
        Assert.Equal(2, await Denied(db, id));
        Assert.Equal(1, await Denied(db, plex));

        var api = await admin.GetAsync($"/api/interventions/{intervention.Id}", Ct);
        Assert.Equal("no-store", api.Headers.CacheControl?.ToString());
        Assert.Equal(("QUEUED", "En file"), await StateAsync(api));
        Assert.Equal(HttpStatusCode.NotFound, (await admin.GetAsync($"/api/interventions/{Guid.NewGuid()}", Ct)).StatusCode);
    }

    /// <summary>Refus de commande audités sur le service (REQ-SEC06).</summary>
    private static Task<int> Denied(HomeOpsDbContext db, Guid service) =>
        db.AuditEvents.CountAsync(e => e.Action == "docker.intervention" && e.TargetId == service && e.Outcome == AuditOutcome.Denied, Ct);

    private static Task<int> ModeChanges(HomeOpsDbContext db, Guid service) =>
        db.AuditEvents.CountAsync(e => e.Action == "service.mode" && e.TargetId == service && e.Outcome == AuditOutcome.Success, Ct);

    private static async Task<(string?, string?)> StateAsync(HttpResponseMessage api)
    {
        var json = JsonDocument.Parse(await api.Content.ReadAsStringAsync(Ct)).RootElement;
        return (json.GetProperty("state").GetString(), json.GetProperty("label").GetString());
    }

    [Theory]
    [InlineData("Maintenance", ServiceMode.Maintenance)]
    [InlineData("Suspended", ServiceMode.Suspended)]
    public async Task A_stop_needs_a_protection_persisted_with_the_queued_command(string protection, ServiceMode mode)
    {
        var (app, admin, worker, id) = await SetupAsync(pg);
        await using var _ = app;
        await using var __ = worker;
        await using var db = app.Db();

        var confirm = await (await admin.GetAsync($"/services/{id}?confirm=stop", Ct)).TextAsync();
        Assert.Contains("Protection du service, appliquée avant l’envoi et conservée quel que soit le résultat", confirm);

        var unprotected = await InterveneAsync(admin, id, "Stop", Guid.NewGuid());
        Assert.Equal(HttpStatusCode.UnprocessableEntity, unprotected.StatusCode);
        var page = await unprotected.TextAsync();
        Assert.Contains("Choisissez la protection du service avant l'arrêt", page);
        Assert.Contains("name=\"protection\"", page); // confirmation reproposée
        var tooShort = await InterveneAsync(admin, id, "Stop", Guid.NewGuid(), protection: "Maintenance", minutes: 4);
        Assert.Equal(HttpStatusCode.UnprocessableEntity, tooShort.StatusCode);
        Assert.Contains("La maintenance dure de 5 minutes à 7 jours.", await tooShort.TextAsync());
        Assert.False(await db.Interventions.AnyAsync(Ct));
        Assert.Equal(ServiceMode.Normal, await db.Services.Where(s => s.Id == id).Select(s => s.Mode).SingleAsync(Ct));
        Assert.Equal(2, await Denied(db, id));

        var before = DateTimeOffset.UtcNow;
        var key = Guid.NewGuid();
        Assert.Equal($"/services/{id}?docker=queued", (await InterveneAsync(admin, id, "Stop", key, protection: protection, minutes: 30)).Location());

        // Protection et mise en file validées ensemble, avant tout envoi (REQ-D05).
        var service = await db.Services.AsNoTracking().SingleAsync(s => s.Id == id, Ct);
        var intervention = await db.Interventions.AsNoTracking().SingleAsync(Ct);
        Assert.Equal((mode, (ProtectionMode?)Enum.Parse<ProtectionMode>(protection), InterventionState.Queued),
            (service.Mode, intervention.ProtectionSnapshot, intervention.State));
        var maintenance = await db.Maintenances.AsNoTracking().SingleOrDefaultAsync(Ct);
        if (mode == ServiceMode.Maintenance)
        {
            Assert.Equal("Arrêt du conteneur", maintenance!.Reason);
            Assert.InRange(maintenance.EndsAt, before.AddMinutes(30), DateTimeOffset.UtcNow.AddMinutes(30));
        }
        else
            Assert.Null(maintenance);
        // La durée ne fait pas partie de l'empreinte : un double envoi reste le même, une autre protection est un conflit.
        Assert.Equal($"/services/{id}?docker=queued", (await InterveneAsync(admin, id, "Stop", key, protection: protection, minutes: 60)).Location());
        var other = mode == ServiceMode.Maintenance ? "Suspended" : "Maintenance";
        Assert.Equal(HttpStatusCode.Conflict, (await InterveneAsync(admin, id, "Stop", key, protection: other, minutes: 30)).StatusCode);
        Assert.Equal(1, await db.Interventions.CountAsync(Ct));
        // Le changement de mode fait par l'arrêt est audité comme un changement manuel (REQ-SEC06, RM17).
        Assert.Equal((1, 3), (await ModeChanges(db, id), await Denied(db, id)));
    }

    [Fact]
    public async Task A_stop_keeps_a_covering_protection_and_replaces_a_shorter_one()
    {
        var (app, admin, worker, id) = await SetupAsync(pg);
        await using var _ = app;
        await using var __ = worker;
        await using var db = app.Db();
        Task<Service> ServiceAsync() => db.Services.AsNoTracking().SingleAsync(s => s.Id == id, Ct);
        async Task<HttpResponseMessage> ModeAsync(string mode, int minutes = 0) => await admin.PostFormAsync($"/services/{id}/mode", new()
        {
            ["mode"] = mode, ["modeRevision"] = (await ServiceAsync()).ModeRevision.ToString(), ["durationMinutes"] = minutes.ToString(),
        }, tokenPage: $"/services/{id}");
        async Task StopAsync(string protection, int? minutes = null)
        {
            Assert.Equal($"/services/{id}?docker=queued", (await InterveneAsync(admin, id, "Stop", Guid.NewGuid(), protection: protection, minutes: minutes)).Location());
            await db.Interventions.ExecuteUpdateAsync(u => u.SetProperty(i => i.State, InterventionState.Succeeded)
                .SetProperty(i => i.CompletedAt, DateTimeOffset.UtcNow), Ct);
        }
        Task<Maintenance> ActiveAsync() => db.Maintenances.AsNoTracking().SingleAsync(m => m.EndedAt == null, Ct);
        async Task ShiftAsync(TimeSpan endsIn) // durée conservée (ck_maintenance_duration)
        {
            var active = await ActiveAsync();
            var delta = DateTimeOffset.UtcNow + endsIn - active.EndsAt;
            await db.Maintenances.Where(m => m.Id == active.Id).ExecuteUpdateAsync(u => u
                .SetProperty(m => m.StartedAt, active.StartedAt + delta).SetProperty(m => m.EndsAt, active.EndsAt + delta), Ct);
        }

        // Maintenance de 7 jours : un arrêt avec 5 minutes la garde telle quelle, sans changement de mode.
        Assert.Equal($"/services/{id}", (await ModeAsync("Maintenance", 10_080)).Location());
        var week = await ActiveAsync();
        var revision = (await ServiceAsync()).ModeRevision;
        Assert.Contains("prolongée si la durée choisie va au-delà, jamais abrégée.", await (await admin.GetAsync($"/services/{id}?confirm=stop", Ct)).TextAsync());
        await StopAsync("Maintenance", 5);
        var kept = await ActiveAsync();
        Assert.Equal((week.Id, week.EndsAt, revision, 1), (kept.Id, kept.EndsAt, (await ServiceAsync()).ModeRevision, await ModeChanges(db, id)));

        // Maintenance plus courte que la durée choisie : remplacée, donc prolongée.
        await ShiftAsync(TimeSpan.FromMinutes(5));
        var before = DateTimeOffset.UtcNow;
        await StopAsync("Maintenance", 10_080);
        var longer = await ActiveAsync();
        Assert.NotEqual(week.Id, longer.Id);
        Assert.InRange(longer.EndsAt, before.AddDays(7), DateTimeOffset.UtcNow.AddDays(7));
        Assert.Equal((revision + 1, 2), ((await ServiceAsync()).ModeRevision, await ModeChanges(db, id)));

        // Maintenance échue mais pas encore close par le worker : remplacée, elle ne rend pas le service au mode normal.
        await ShiftAsync(TimeSpan.FromMinutes(-1));
        await StopAsync("Maintenance", 30);
        var renewed = await ActiveAsync();
        Assert.Equal("Arrêt du conteneur", renewed.Reason);
        Assert.Equal(0, await db.EndExpiredMaintenancesAsync(DateTimeOffset.UtcNow, Ct));
        Assert.Equal((ServiceMode.Maintenance, 3), ((await ServiceAsync()).Mode, await ModeChanges(db, id)));

        // Suspension en cours : un arrêt avec suspension la garde ; le texte annonce qu'une maintenance la remplacerait.
        Assert.Equal($"/services/{id}", (await ModeAsync("Suspended")).Location());
        revision = (await ServiceAsync()).ModeRevision;
        Assert.Contains("Surveillance suspendue : choisir la maintenance la remplace par une maintenance bornée.",
            await (await admin.GetAsync($"/services/{id}?confirm=stop", Ct)).TextAsync());
        await StopAsync("Suspended");
        var suspended = await ServiceAsync();
        Assert.Equal((ServiceMode.Suspended, revision, 4), (suspended.Mode, suspended.ModeRevision, await ModeChanges(db, id)));
        Assert.False(await db.Maintenances.AnyAsync(m => m.EndedAt == null, Ct));
    }

    [Fact]
    public async Task Start_and_restart_never_lift_a_protection()
    {
        var (app, admin, worker, id) = await SetupAsync(pg);
        await using var _ = app;
        await using var __ = worker;
        await using var db = app.Db();
        var revision = await db.Services.Where(s => s.Id == id).Select(s => s.ModeRevision).SingleAsync(Ct);
        Assert.Equal($"/services/{id}", (await admin.PostFormAsync($"/services/{id}/mode",
            new() { ["mode"] = "Suspended", ["modeRevision"] = revision.ToString() }, tokenPage: $"/services/{id}")).Location());

        Assert.Contains("La suspension en cours reste en place.", await (await admin.GetAsync($"/services/{id}?confirm=start", Ct)).TextAsync());
        foreach (var action in new[] { "Start", "Restart" })
        {
            // Une protection envoyée avec un démarrage est ignorée : seul l'arrêt en porte une.
            Assert.Equal($"/services/{id}?docker=queued",
                (await InterveneAsync(admin, id, action, Guid.NewGuid(), protection: "Maintenance", minutes: 30)).Location());
            await db.Interventions.ExecuteUpdateAsync(u => u.SetProperty(i => i.State, InterventionState.Succeeded)
                .SetProperty(i => i.CompletedAt, DateTimeOffset.UtcNow), Ct);
        }

        var service = await db.Services.AsNoTracking().SingleAsync(s => s.Id == id, Ct);
        Assert.Equal((ServiceMode.Suspended, revision + 1), (service.Mode, service.ModeRevision));
        Assert.False(await db.Maintenances.AnyAsync(Ct));
        Assert.All(await db.Interventions.AsNoTracking().ToListAsync(Ct), i => Assert.Null(i.ProtectionSnapshot));
    }

    [Fact]
    public async Task A_command_needs_an_explicit_confirmation_the_current_link_and_a_live_worker()
    {
        var (app, admin, worker, id) = await SetupAsync(pg);
        await using var _ = app;
        await using var __ = worker;
        await using var db = app.Db();

        var unconfirmed = await InterveneAsync(admin, id, "Start", Guid.NewGuid(), confirmed: false);
        Assert.Equal(HttpStatusCode.BadRequest, unconfirmed.StatusCode);
        Assert.Contains("Confirmez l'action et sa cible.", await unconfirmed.TextAsync());
        Assert.Equal(HttpStatusCode.BadRequest, (await InterveneAsync(admin, id, "Kill", Guid.NewGuid())).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await InterveneAsync(admin, id, "Start", Guid.Empty)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await admin.PostFormAsync($"/services/{Guid.NewGuid()}/interventions", new()
        {
            ["action"] = "Start", ["associationRevision"] = "1", ["key"] = Guid.NewGuid().ToString(), ["confirmed"] = "true",
        }, tokenPage: $"/services/{id}")).StatusCode);

        // Confirmation affichée avant un changement de conteneur : refusée, à refaire sur la nouvelle cible (spec §10.4).
        Assert.Equal($"/services/{id}?docker=associated", (await AssociateAsync(admin, id, Other, 1)).Location());
        var stale = await InterveneAsync(admin, id, "Start", Guid.NewGuid(), revision: 1);
        Assert.Equal(HttpStatusCode.Conflict, stale.StatusCode);
        Assert.Contains("Le conteneur associé a changé entre-temps : vérifiez la cible et confirmez de nouveau.", await stale.TextAsync());
        var bare = await InventoryTests.ServiceAsync(admin, "NAS");
        Assert.Equal(HttpStatusCode.Conflict, (await InterveneAsync(admin, bare, "Start", Guid.NewGuid(), revision: 0)).StatusCode);
        Assert.DoesNotContain("Confirmer</button>", await (await admin.GetAsync($"/services/{bare}?confirm=start", Ct)).TextAsync());

        // Worker arrêté : rien n'est mis en file ni protégé.
        await db.WorkerHeartbeats.ExecuteUpdateAsync(u => u.SetProperty(b => b.LastSeenAt, DateTimeOffset.UtcNow.AddHours(-1)), Ct);
        var asleep = await InterveneAsync(admin, id, "Stop", Guid.NewGuid(), revision: 2, protection: "Suspended");
        Assert.Equal(HttpStatusCode.ServiceUnavailable, asleep.StatusCode);
        Assert.Contains("le worker ne répond pas", await asleep.TextAsync());
        Assert.False(await db.Interventions.AnyAsync(Ct));
        Assert.Equal(ServiceMode.Normal, await db.Services.Where(s => s.Id == id).Select(s => s.Mode).SingleAsync(Ct));
        Assert.Equal((3, 1), (await Denied(db, id), await Denied(db, bare))); // non confirmée, périmée, worker arrêté
    }

    [Fact]
    public async Task Concurrent_commands_on_one_container_queue_a_single_intervention()
    {
        var (app, admin, worker, id) = await SetupAsync(pg);
        await using var _ = app;
        await using var __ = worker;

        var responses = await Task.WhenAll(Enumerable.Range(0, 6).Select(i =>
            InterveneAsync(admin, id, i % 2 == 0 ? "Restart" : "Stop", Guid.NewGuid(), protection: "Suspended")));

        Assert.Single(responses, r => r.StatusCode == HttpStatusCode.Redirect);
        Assert.All(responses.Where(r => r.StatusCode != HttpStatusCode.Redirect), r => Assert.Equal(HttpStatusCode.Conflict, r.StatusCode));
        await using var db = app.Db();
        Assert.Equal(1, await db.Interventions.CountAsync(Ct));
    }

    [Fact]
    public async Task Only_an_admin_with_an_anti_forgery_token_can_command_a_container()
    {
        var (app, admin, worker, id) = await SetupAsync(pg);
        await using var _ = app;
        await using var __ = worker;
        var token = await Forms.TokenAsync(admin, $"/services/{id}");
        FormUrlEncodedContent Form(string? csrf) => new(new Dictionary<string, string>
        {
            ["action"] = "Restart", ["associationRevision"] = "1", ["key"] = Guid.NewGuid().ToString(), ["confirmed"] = "true",
            ["__RequestVerificationToken"] = csrf ?? "",
        });

        Assert.StartsWith("/auth/login", (await app.Browser().PostAsync($"/services/{id}/interventions", Form(token), Ct)).Location());
        Assert.Equal(HttpStatusCode.Unauthorized, (await app.Browser().GetAsync($"/api/interventions/{Guid.NewGuid()}", Ct)).StatusCode);
        var kiosk = app.Browser();
        Assert.Equal("/kiosk", (await kiosk.PostFormAsync("/kiosk/activate", new() { ["KioskSecret"] = TestApp.KioskSecret })).Location());
        Assert.StartsWith("/auth/login", (await kiosk.PostAsync($"/services/{id}/interventions",
            Form(await Forms.TokenAsync(kiosk, "/kiosk/activate")), Ct)).Location());
        Assert.Equal(HttpStatusCode.BadRequest, (await admin.PostAsync($"/services/{id}/interventions", Form(null), Ct)).StatusCode);

        await using var db = app.Db();
        Assert.False(await db.Interventions.AnyAsync(Ct));
    }

    [Fact]
    public async Task The_outcome_is_shown_without_claiming_the_service_is_back()
    {
        var (app, admin, worker, id) = await SetupAsync(pg);
        await using var _ = app;
        await using var __ = worker;
        await using var db = app.Db();
        Assert.Equal($"/services/{id}?docker=queued", (await InterveneAsync(admin, id, "Restart", Guid.NewGuid())).Location());

        async Task<string> ShowAsync(InterventionState state, string? code = null, DateTimeOffset? dispatched = null)
        {
            await db.Interventions.ExecuteUpdateAsync(u => u.SetProperty(i => i.State, state).SetProperty(i => i.ResultCode, code)
                .SetProperty(i => i.DispatchedAt, dispatched)
                .SetProperty(i => i.CompletedAt, state.IsTerminal() ? DateTimeOffset.UtcNow : null), Ct);
            return await (await admin.GetAsync($"/services/{id}", Ct)).TextAsync();
        }

        var running = await ShowAsync(InterventionState.Running, dispatched: DateTimeOffset.UtcNow);
        Assert.Contains("En cours", running);
        Assert.Contains("data-label=\"En cours\"", running);
        // Au-delà du délai de commande, le libellé suivi change : la fiche se recharge sans action (spec §10.4).
        Assert.Contains("Sans réponse", await ShowAsync(InterventionState.Running, dispatched: DateTimeOffset.UtcNow.AddMinutes(-1)));
        var tracked = await db.Interventions.AsNoTracking().SingleAsync(Ct);
        Assert.Equal(("RUNNING", "Sans réponse"), await StateAsync(await admin.GetAsync($"/api/interventions/{tracked.Id}", Ct)));

        var succeeded = await ShowAsync(InterventionState.Succeeded, dispatched: DateTimeOffset.UtcNow);
        Assert.Contains("Réussie", succeeded);
        Assert.Contains("seules les sondes déclarent le service rétabli", succeeded); // REQ-D11
        Assert.DoesNotContain("data-intervention", succeeded); // plus de suivi une fois l'issue connue
        Assert.Contains("Chaque commande nécessite une confirmation.", succeeded);

        var failed = await ShowAsync(InterventionState.Failed, "CONTAINER_BUSY", DateTimeOffset.UtcNow);
        Assert.Contains("Échouée", failed);
        Assert.Contains("Le connecteur exécute déjà une commande sur ce conteneur.", failed);

        // Résultat indéterminé : le conteneur reste bloqué jusqu'à la levée contrôlée du verrou (REQ-D10).
        var unknown = await ShowAsync(InterventionState.Unknown, "CONNECTOR_INTERRUPTED", DateTimeOffset.UtcNow);
        Assert.Contains("Résultat indéterminé, vérifier avant nouvelle action. Le connecteur a été interrompu pendant l'opération.", unknown);
        Assert.Contains("Nouvelle commande impossible", unknown);
        Assert.Contains($"Référence pour l’exploitant : <code class=\"mono\">{tracked.Id}</code>", unknown);
        Assert.Equal(HttpStatusCode.Conflict, (await InterveneAsync(admin, id, "Start", Guid.NewGuid())).StatusCode);

        // Verrou levé par l'exploitant (procédure locale) : résultat toujours indéterminé, levée affichée, conteneur libre.
        await db.Interventions.ExecuteUpdateAsync(u => u.SetProperty(i => i.LockReleasedAt, DateTimeOffset.UtcNow)
            .SetProperty(i => i.LockReleaseReason, "Conteneur vérifié dans Docker").SetProperty(i => i.VerifiedBy, "Alice"), Ct);
        var released = await (await admin.GetAsync($"/services/{id}", Ct)).TextAsync();
        Assert.Contains("Indéterminée", released);
        Assert.Contains("Résultat indéterminé ; verrou levé par l'exploitant (Alice) : Conteneur vérifié dans Docker", released);
        Assert.DoesNotContain("Référence pour l’exploitant", released);
        Assert.Contains("Chaque commande nécessite une confirmation.", released);
        Assert.Equal($"/services/{id}?docker=queued", (await InterveneAsync(admin, id, "Start", Guid.NewGuid())).Location());
    }

    [Fact]
    public async Task After_a_restore_commands_wait_for_the_end_of_recovery()
    {
        var (app, admin, worker, id) = await SetupAsync(pg);
        await using var _ = app;
        await using var __ = worker;
        await using var db = app.Db();
        var restored = DateTimeOffset.UtcNow.AddMinutes(-2);
        await db.InstanceSettings.ExecuteUpdateAsync(u => u.SetProperty(s => s.RecoverySince, restored), Ct);

        // Mode de récupération (REQ-OPS04) : refus audité, sans file ni protection, et raison affichée.
        var refused = await InterveneAsync(admin, id, "Stop", Guid.NewGuid(), protection: "Suspended");
        Assert.Equal(HttpStatusCode.ServiceUnavailable, refused.StatusCode);
        Assert.Contains("Commande impossible : instance restaurée, commandes suspendues jusqu'au rapprochement par l'exploitant.", await refused.TextAsync());
        Assert.False(await db.Interventions.AnyAsync(Ct));
        Assert.Equal(ServiceMode.Normal, await db.Services.Where(s => s.Id == id).Select(s => s.Mode).SingleAsync(Ct));
        Assert.Equal(1, await Denied(db, id));
        var page = await (await admin.GetAsync($"/services/{id}?confirm=stop", Ct)).TextAsync();
        Assert.Contains("Commandes suspendues depuis la restauration du", page);
        Assert.DoesNotContain("Confirmer</button>", page);
        Assert.DoesNotContain("Chaque commande nécessite une confirmation.", page);
        Assert.Contains("Instance restaurée le", await (await admin.GetAsync("/", Ct)).TextAsync());

        // Mode levé par l'exploitant : la commande est de nouveau acceptée.
        await db.InstanceSettings.ExecuteUpdateAsync(u => u.SetProperty(s => s.RecoverySince, (DateTimeOffset?)null), Ct);
        Assert.Equal($"/services/{id}?docker=queued", (await InterveneAsync(admin, id, "Restart", Guid.NewGuid())).Location());
        Assert.DoesNotContain("Instance restaurée le", await (await admin.GetAsync("/", Ct)).TextAsync());
    }
}
