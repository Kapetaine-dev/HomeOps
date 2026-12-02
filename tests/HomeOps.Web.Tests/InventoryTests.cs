using System.Net;
using System.Text.RegularExpressions;
using HomeOps.Data;
using HomeOps.Data.Tests;
using Microsoft.AspNetCore.Hosting;
using Microsoft.EntityFrameworkCore;

namespace HomeOps.Web.Tests;

/// <summary>REC05 à REC07 : inventaire des services et des sondes, politique de cibles, suppression.</summary>
public sealed partial class InventoryTests(PostgresFixture pg) : IClassFixture<PostgresFixture>
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    internal static async Task<(TestApp App, HttpClient Admin)> AdminAsync(PostgresFixture pg)
    {
        var app = await TestApp.CreateAsync(pg);
        var admin = app.Browser();
        await app.InitializeAsync(admin);
        await TestApp.LoginAsync(admin);
        return (app, admin);
    }

    private static async Task<HttpResponseMessage> CreateServiceAsync(HttpClient admin, string name, string? notes = null) =>
        await admin.PostFormAsync("/services", new() { ["Name"] = name, ["Address"] = "https://nas.lan", ["Notes"] = notes ?? "" },
            tokenPage: "/services/new");

    internal static async Task<Guid> ServiceAsync(HttpClient admin, string name) =>
        Guid.Parse((await CreateServiceAsync(admin, name)).Location()!.Split('/')[^1]);

    internal static Task<HttpResponseMessage> AddProbeAsync(HttpClient admin, Guid serviceId, string name, string target,
        string type = "Http", string? port = null) =>
        admin.PostFormAsync($"/services/{serviceId}/probes", new() { ["Name"] = name, ["Type"] = type, ["Target"] = target, ["Port"] = port ?? "" },
            tokenPage: $"/services/{serviceId}/probes/new");

    [Fact]
    public async Task A_service_without_probe_is_unknown_and_its_notes_stay_plain_text()
    {
        var (app, admin) = await AdminAsync(pg);
        await using var _ = app;

        var created = await CreateServiceAsync(admin, "Nextcloud", "<script>alert('x')</script>");
        var page = await (await admin.GetAsync(created.Location(), Ct)).Content.ReadAsStringAsync(Ct);

        Assert.Contains("Inconnu", page);
        Assert.Contains("Aucune sonde de disponibilité", page);
        Assert.Contains("&lt;script&gt;alert(&#x27;x&#x27;)&lt;/script&gt;", page);
        Assert.DoesNotContain("<script>alert", page);
    }

    [Fact]
    public async Task Twenty_services_at_most_with_case_insensitive_unique_names()
    {
        var (app, admin) = await AdminAsync(pg);
        await using var _ = app;
        for (var i = 1; i <= 20; i++)
            Assert.Equal(HttpStatusCode.Redirect, (await CreateServiceAsync(admin, $"Service {i}")).StatusCode);

        var tooMany = await CreateServiceAsync(admin, "Service 21");
        Assert.Equal(HttpStatusCode.BadRequest, tooMany.StatusCode);
        Assert.Contains("Limite atteinte : 20 services au plus.", await tooMany.TextAsync());

        await using (var db = app.Db())
            await db.Services.Where(s => s.Name == "Service 20").ExecuteDeleteAsync(Ct);
        var duplicate = await CreateServiceAsync(admin, "service 1");
        Assert.Equal(HttpStatusCode.BadRequest, duplicate.StatusCode);
        Assert.Contains("Un service porte déjà ce nom.", await duplicate.TextAsync());
    }

    [Fact]
    public async Task A_concurrent_edit_is_refused_with_a_version_conflict()
    {
        var (app, admin) = await AdminAsync(pg);
        await using var _ = app;
        var id = await ServiceAsync(admin, "Grafana");
        var version = Version().Match(await admin.GetStringAsync($"/services/{id}/edit", Ct)).Groups[1].Value;

        Dictionary<string, string> Edit(string name) => new() { ["Name"] = name, ["Address"] = "https://grafana.lan", ["Version"] = version };
        var first = await admin.PostFormAsync($"/services/{id}", Edit("Grafana A"), tokenPage: $"/services/{id}/edit");
        var second = await admin.PostFormAsync($"/services/{id}", Edit("Grafana B"), tokenPage: $"/services/{id}/edit");

        Assert.Equal(HttpStatusCode.Redirect, first.StatusCode);
        Assert.Equal(HttpStatusCode.Conflict, second.StatusCode);
        Assert.Contains("modifié entre-temps", await second.TextAsync());
        await using var db = app.Db();
        Assert.Equal("Grafana A", await db.Services.Where(s => s.Id == id).Select(s => s.Name).SingleAsync(Ct));
    }

    [Fact]
    public async Task A_service_accepts_three_probes_at_most()
    {
        var (app, admin) = await AdminAsync(pg);
        await using var _ = app;
        var id = await ServiceAsync(admin, "Jellyfin");
        for (var i = 1; i <= 3; i++)
            Assert.Equal(HttpStatusCode.Redirect, (await AddProbeAsync(admin, id, $"Sonde {i}", $"https://192.0.2.{i}/")).StatusCode);

        var fourth = await AddProbeAsync(admin, id, "Sonde 4", "https://192.0.2.4/");

        Assert.Equal(HttpStatusCode.BadRequest, fourth.StatusCode);
        Assert.Contains("Limite atteinte : 3 sondes au plus par service.", await fourth.TextAsync());
        await using var db = app.Db();
        Assert.Equal(3, await db.ProbeStates.CountAsync(s => db.Probes.Any(p => p.Id == s.ProbeId && p.ServiceId == id), Ct));
    }

    [Theory]
    [InlineData("Http", "https://admin:secret@192.0.2.10/", null, "ne doit pas contenir d'identifiants")]
    [InlineData("Http", "http://127.0.0.1/", null, "n'est pas autorisée par la politique réseau")]
    [InlineData("Http", "http://[fd00::1]/", null, "n'est pas autorisée par la politique réseau")]
    [InlineData("Tcp", "192.0.2.10", "22", "Le port 22 n'est pas autorisé")]
    [InlineData("Http", "https://nas.example.com/", null, "n'appartient à aucun domaine autorisé")]
    public async Task Targets_outside_the_policy_are_refused_explicitly(string type, string target, string? port, string message)
    {
        var (app, admin) = await AdminAsync(pg);
        await using var _ = app;
        var id = await ServiceAsync(admin, "Cible");

        var refused = await AddProbeAsync(admin, id, "Sonde", target, type, port);

        Assert.Equal(HttpStatusCode.BadRequest, refused.StatusCode);
        Assert.Contains(message, await refused.TextAsync());
        await using var db = app.Db();
        Assert.False(await db.Probes.AnyAsync(Ct));
    }

    [Fact]
    public async Task A_refused_port_is_reported_on_the_port_field()
    {
        var (app, admin) = await AdminAsync(pg);
        await using var _ = app;
        var id = await ServiceAsync(admin, "SSH");

        var page = await (await AddProbeAsync(admin, id, "SSH", "192.0.2.5", "Tcp", "22")).Content.ReadAsStringAsync(Ct);

        Assert.Matches("<input id=\"Port\"[^>]*aria-invalid=\"true\"", page);
        Assert.DoesNotMatch("<input id=\"Target\"[^>]*aria-invalid", page);
    }

    [Theory]
    [InlineData("HomeOps:Targets:Networks:0", "192.0.2.0/33")]
    [InlineData("HomeOps:Targets:Ports:0", "443-80")]
    [InlineData("HomeOps:Targets:Ports:0", "0")]
    public async Task An_invalid_target_policy_stops_the_startup(string key, string value)
    {
        await using var app = await TestApp.CreateAsync(pg, configure: b => b.UseSetting(key, value));

        var error = Assert.ThrowsAny<Exception>(() => app.Browser());

        Assert.Contains($"{key[..^2]} : « {value} » est invalide", error.ToString());
    }

    [Theory]
    [InlineData(IncidentStatus.Open)]
    [InlineData(IncidentStatus.Acknowledged)]
    public async Task Replacing_the_target_of_a_probe_in_incident_needs_confirmation_and_closes_the_incident(IncidentStatus status)
    {
        var (app, admin) = await AdminAsync(pg);
        await using var _ = app;
        var serviceId = await ServiceAsync(admin, "Gitea");
        await AddProbeAsync(admin, serviceId, "HTTP", "https://192.0.2.20/");
        await using var db = app.Db();
        var probe = await db.Probes.SingleAsync(Ct);
        var now = DateTimeOffset.UtcNow;
        var incident = new Incident
        {
            Id = Guid.NewGuid(), ProbeId = probe.Id, ProbeRevision = probe.Revision, TargetSnapshot = probe.Target,
            TypeSnapshot = probe.Type, Status = status, FirstFailureAt = now, OpenedAt = now,
            AcknowledgedAt = status == IncidentStatus.Acknowledged ? now : null,
        };
        db.Incidents.Add(incident);
        db.Notifications.Add(new Notification
        {
            Id = Guid.NewGuid(), EventKey = $"opened:{incident.Id}", Recipient = "admin@example.com", Type = NotificationType.IncidentOpened,
            IncidentId = incident.Id, State = NotificationState.Pending, NextAttemptAt = now, CreatedAt = now,
        });
        db.Notifications.Add(new Notification
        {
            Id = Guid.NewGuid(), EventKey = $"tls:{probe.Id}", Recipient = "admin@example.com", Type = NotificationType.TlsWarning, LastError = "SMTP_UNCERTAIN",
            ProbeId = probe.Id, State = NotificationState.Pending, NextAttemptAt = now, CreatedAt = now,
        });
        await db.ProbeStates.Where(s => s.ProbeId == probe.Id).ExecuteUpdateAsync(u => u.SetProperty(s => s.FailStreak, 3), Ct);
        await db.SaveChangesAsync(Ct);

        Dictionary<string, string> Replace(bool confirm) => new()
        {
            ["Name"] = "HTTP", ["Type"] = "Http", ["Target"] = "https://192.0.2.21/", ["Revision"] = "1",
            ["ConfirmReplacement"] = confirm ? "true" : "false",
        };
        var unconfirmed = await admin.PostFormAsync($"/probes/{probe.Id}", Replace(false), tokenPage: $"/probes/{probe.Id}/edit");
        Assert.Equal(HttpStatusCode.Conflict, unconfirmed.StatusCode);
        Assert.Contains("Cette sonde a un incident actif", await unconfirmed.TextAsync());
        Assert.Equal(status, await db.Incidents.Select(i => i.Status).SingleAsync(Ct));

        var confirmed = await admin.PostFormAsync($"/probes/{probe.Id}", Replace(true), tokenPage: $"/probes/{probe.Id}/edit");

        Assert.Equal(HttpStatusCode.Redirect, confirmed.StatusCode);
        var closed = await db.Incidents.AsNoTracking().SingleAsync(Ct);
        Assert.Equal((IncidentStatus.Closed, ClosureReason.ConfigurationReplaced, "https://192.0.2.20/"),
            (closed.Status, closed.ClosureReason, closed.TargetSnapshot));
        // Non expédiée : annulée ; peut-être partie (tentative incertaine) : arrêtée en UNKNOWN, sans relance.
        Assert.Equal([(NotificationType.IncidentOpened, NotificationState.Canceled), (NotificationType.TlsWarning, NotificationState.Unknown)],
            (await db.Notifications.OrderBy(n => n.Type).Select(n => new { n.Type, n.State }).ToListAsync(Ct)).Select(n => (n.Type, n.State)));
        var replaced = await db.Probes.AsNoTracking().SingleAsync(Ct);
        Assert.Equal(("https://192.0.2.21/", 2), (replaced.Target, replaced.Revision));
        var state = await db.ProbeStates.AsNoTracking().SingleAsync(Ct);
        Assert.Equal((0, HealthState.Unknown), (state.FailStreak, state.HealthState));
    }

    [Fact]
    public async Task Deleting_a_service_needs_its_name_and_removes_its_data()
    {
        var (app, admin) = await AdminAsync(pg);
        await using var _ = app;
        var id = await ServiceAsync(admin, "NAS");
        await AddProbeAsync(admin, id, "TCP", "192.0.2.30", "Tcp", "443");
        await using var db = app.Db();
        var version = await db.Services.Where(s => s.Id == id).Select(s => s.Version).SingleAsync(Ct);

        Dictionary<string, string> Delete(string name) => new() { ["confirmationName"] = name, ["version"] = version.ToString() };
        var wrong = await admin.PostFormAsync($"/services/{id}/delete", Delete("Autre"), tokenPage: $"/services/{id}/delete");
        var deleted = await admin.PostFormAsync($"/services/{id}/delete", Delete("nas"), tokenPage: $"/services/{id}/delete");

        Assert.Contains("Saisissez exactement le nom du service.", await wrong.TextAsync());
        Assert.Equal("/services", deleted.Location());
        Assert.False(await db.Services.AnyAsync(Ct));
        Assert.False(await db.Probes.AnyAsync(Ct));
        Assert.False(await db.ProbeStates.AnyAsync(Ct));
        Assert.True(await db.AuditEvents.AnyAsync(e => e.Action == "service.delete" && e.TargetId == id, Ct));
    }

    [Fact]
    public async Task Deleting_is_refused_while_a_docker_operation_is_pending()
    {
        var (app, admin) = await AdminAsync(pg);
        await using var _ = app;
        var id = await ServiceAsync(admin, "Plex");
        await using var db = app.Db();
        var container = new string('a', 64);
        var association = new DockerAssociation
        {
            Id = Guid.NewGuid(), ServiceId = id, ConnectorId = "connecteur", ContainerId = container, ActiveFrom = DateTimeOffset.UtcNow,
        };
        db.DockerAssociations.Add(association);
        db.Interventions.Add(new Intervention
        {
            Id = Guid.NewGuid(), AssociationId = association.Id, ConnectorId = "connecteur", ContainerId = container,
            IdempotencyKey = Guid.NewGuid(), RequestHash = new byte[32], Action = InterventionAction.Start,
            State = InterventionState.Queued, RequestedAt = DateTimeOffset.UtcNow,
        });
        await db.SaveChangesAsync(Ct);
        var version = await db.Services.Where(s => s.Id == id).Select(s => s.Version).SingleAsync(Ct);

        var refused = await admin.PostFormAsync($"/services/{id}/delete",
            new() { ["confirmationName"] = "Plex", ["version"] = version.ToString() }, tokenPage: $"/services/{id}/delete");

        Assert.Equal(HttpStatusCode.Conflict, refused.StatusCode);
        Assert.Contains("une opération Docker est en cours ou indéterminée", await refused.TextAsync());
        Assert.True(await db.Services.AnyAsync(Ct));
    }

    [GeneratedRegex("name=\"Version\" value=\"(\\d+)\"")]
    private static partial Regex Version();
}
