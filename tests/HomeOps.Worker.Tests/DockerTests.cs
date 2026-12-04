using System.Security.Cryptography.X509Certificates;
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
/// REC17 (worker) : vérifications de conteneur et relevé d'état par le vrai connecteur en mTLS, devant un faux Docker ;
/// refus du connecteur, connecteur absent, non épinglé ou muet.
/// </summary>
public sealed class DockerTests(PostgresFixture pg) : IClassFixture<PostgresFixture>, IAsyncLifetime
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;
    internal static readonly IServiceScopeFactory NoScopes = new ServiceCollection().BuildServiceProvider().GetRequiredService<IServiceScopeFactory>();

    private FakeDocker docker = null!;
    private ConnectorHost connector = null!;
    private FakeContainer running = null!, exited = null!, homeops = null!, outside = null!;
    private string connectionString = null!;
    private readonly string missing = new('9', 64);

    public async ValueTask InitializeAsync()
    {
        docker = await FakeDocker.StartAsync();
        running = docker.Add();
        exited = docker.Add(c => c.State = "exited");
        homeops = docker.Add(c => c.Labels["homeops.component"] = "web");
        outside = docker.Add();
        connector = await ConnectorHost.StartAsync(docker, [running.Id, exited.Id, homeops.Id, missing]);
        connectionString = await pg.CreateDatabaseAsync("d" + Guid.NewGuid().ToString("N"));
        await PostgresFixture.MigrateAsync(connectionString);
    }

    public async ValueTask DisposeAsync()
    {
        await connector.DisposeAsync();
        await docker.DisposeAsync();
    }

    private ConnectorSettings Settings(X509Certificate2? client = null, string? pinned = null) => Settings(connector, client, pinned);

    /// <summary>Configuration du worker : URL du connecteur (nom du certificat), certificat client et certificat épinglé.</summary>
    internal static ConnectorSettings Settings(ConnectorHost connector, X509Certificate2? client = null, string? pinned = null) =>
        Settings(connector.Api.Port, client ?? connector.Client, pinned ?? connector.Server.ExportCertificatePem());

    internal static ConnectorSettings Settings(int port, X509Certificate2 client, string pinned)
    {
        var directory = Directory.CreateTempSubdirectory("homeops-worker-").FullName;
        File.WriteAllText(Path.Combine(directory, "worker.crt"), client.ExportCertificatePem());
        File.WriteAllText(Path.Combine(directory, "worker.key"), client.GetECDsaPrivateKey()!.ExportPkcs8PrivateKeyPem());
        File.WriteAllText(Path.Combine(directory, "connector.crt"), pinned);
        return ConnectorSettings.From(new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["HomeOps:Connector:Url"] = $"https://localhost:{port}",
            ["HomeOps:Connector:ClientCertificate"] = Path.Combine(directory, "worker.crt"),
            ["HomeOps:Connector:ClientKey"] = Path.Combine(directory, "worker.key"),
            ["HomeOps:Connector:ServerCertificate"] = Path.Combine(directory, "connector.crt"),
        }).Build());
    }

    private HomeOpsDbContext Db() => PostgresFixture.Context(connectionString);

    private async Task<Guid> RequestAsync(string containerId, DateTimeOffset? at = null)
    {
        await using var db = Db();
        var check = new ContainerCheck { Id = Guid.CreateVersion7(), ContainerId = containerId, RequestedAt = at ?? DateTimeOffset.UtcNow };
        db.ContainerChecks.Add(check);
        await db.SaveChangesAsync(Ct);
        return check.Id;
    }

    private async Task<ContainerCheck> CheckAsync(ConnectorClient client, string containerId)
    {
        var id = await RequestAsync(containerId);
        await using var db = Db();
        await new ContainerChecker(NoScopes, client, TimeProvider.System, NullLogger<ContainerChecker>.Instance).RunAsync(db, Ct);
        return await db.ContainerChecks.AsNoTracking().SingleAsync(c => c.Id == id, Ct);
    }

    [Fact]
    public async Task Checks_are_answered_by_the_connector_with_the_state_or_its_refusal()
    {
        using var client = new ConnectorClient(Settings());
        var ids = new[] { running.Id, homeops.Id, outside.Id, missing };
        foreach (var id in ids)
            await RequestAsync(id);
        var stale = await RequestAsync(exited.Id, DateTimeOffset.UtcNow - Associations.Wait - TimeSpan.FromSeconds(1));

        await using var db = Db();
        await new ContainerChecker(NoScopes, client, TimeProvider.System, NullLogger<ContainerChecker>.Instance).RunAsync(db, Ct);

        var checks = await db.ContainerChecks.AsNoTracking().ToDictionaryAsync(c => c.ContainerId, Ct);
        var connectorId = $"https://localhost:{connector.Api.Port}";
        Assert.Equal((ContainerCheckState.Done, connectorId, null, DockerState.Running),
            (checks[running.Id].State, checks[running.Id].ConnectorId, checks[running.Id].ResultCode, checks[running.Id].ObservedState));
        Assert.NotNull(checks[running.Id].ObservedAt);
        Assert.Equal((ContainerCheckState.Done, "CONTAINER_PROTECTED"), (checks[homeops.Id].State, checks[homeops.Id].ResultCode));
        Assert.Equal((ContainerCheckState.Done, "CONTAINER_NOT_ALLOWED"), (checks[outside.Id].State, checks[outside.Id].ResultCode));
        Assert.Equal((ContainerCheckState.Done, "CONTAINER_NOT_FOUND"), (checks[missing].State, checks[missing].ResultCode));
        // Demande que le Web n'attend plus : close sans appel, alors que le conteneur serait autorisé.
        Assert.Equal((ContainerCheckState.Failed, Associations.Expired, null),
            (checks[exited.Id].State, checks[exited.Id].ResultCode, checks[exited.Id].ConnectorId));
        Assert.Equal(stale, checks[exited.Id].Id);
        Assert.Empty(docker.Actions); // une vérification ne pilote rien
    }

    [Fact]
    public async Task Without_a_trusted_connector_the_check_fails_with_a_clean_code()
    {
        using (var none = new ConnectorClient(ConnectorSettings.From(new ConfigurationBuilder().Build())))
            Assert.Equal((ContainerCheckState.Failed, "CONNECTOR_NOT_CONFIGURED"), await StateAsync(none));

        // Certificat présenté par le connecteur différent de celui épinglé : rien n'est envoyé.
        var impostor = Certificates.Create("connector", Certificates.ServerAuth);
        using (var untrusted = new ConnectorClient(Settings(pinned: impostor.ExportCertificatePem())))
            Assert.Equal((ContainerCheckState.Failed, "CONNECTOR_UNREACHABLE"), await StateAsync(untrusted));

        // Certificat client inconnu du connecteur : la poignée de main échoue.
        using (var stranger = new ConnectorClient(Settings(client: Certificates.Create("homeops-worker", Certificates.ClientAuth))))
            Assert.Equal((ContainerCheckState.Failed, "CONNECTOR_UNREACHABLE"), await StateAsync(stranger));

        // Docker trop lent : le worker n'attend pas plus de 5 s.
        docker.InspectDelay = TimeSpan.FromSeconds(8);
        using (var slow = new ConnectorClient(Settings()))
        {
            var started = TimeProvider.System.GetTimestamp();
            Assert.Equal((ContainerCheckState.Failed, "CONNECTOR_RESPONSE_TIMEOUT"), await StateAsync(slow));
            Assert.InRange(TimeProvider.System.GetElapsedTime(started), ConnectorClient.Timeout, ConnectorClient.Timeout + TimeSpan.FromSeconds(2));
        }
        docker.InspectDelay = TimeSpan.Zero;

        using var client = new ConnectorClient(Settings());
        await connector.App.StopAsync(Ct);
        Assert.Equal((ContainerCheckState.Failed, "CONNECTOR_UNREACHABLE"), await StateAsync(client));

        async Task<(ContainerCheckState, string?)> StateAsync(ConnectorClient c)
        {
            var check = await CheckAsync(c, running.Id);
            Assert.Null(check.ObservedState);
            return (check.State, check.ResultCode);
        }
    }

    [Fact]
    public async Task The_reader_records_each_active_link_and_unknown_when_the_connector_cannot_answer()
    {
        using var client = new ConnectorClient(Settings());
        var service = Guid.CreateVersion7();
        await using var db = Db();
        db.Services.Add(new Service { Id = service, Name = "Plex", NormalizedName = "PLEX", Address = "plex.lan" });
        var links = new[]
        {
            Link(running.Id, client.Id!), Link(exited.Id, client.Id!), Link(outside.Id, client.Id!), Link(homeops.Id, "https://ancien-hote:8443"),
        };
        var old = Link(running.Id, client.Id!, active: false);
        db.DockerAssociations.AddRange([.. links, old]);
        await db.SaveChangesAsync(Ct);
        var reader = new DockerReader(NoScopes, client, TimeProvider.System, NullLogger<DockerReader>.Instance);

        await reader.RunAsync(db, Ct);

        Assert.Equal([DockerState.Running, DockerState.Exited, DockerState.Unknown, DockerState.Unknown], await StatesAsync());
        Assert.Null(await db.DockerAssociations.Where(a => a.Id == old.Id).Select(a => a.LastObservedAt).SingleAsync(Ct));

        running.State = "paused";
        await reader.RunAsync(db, Ct);
        Assert.Equal(DockerState.Paused, (await StatesAsync())[0]);

        // Connecteur arrêté : aucun ancien état ne reste présenté comme actuel.
        await connector.App.StopAsync(Ct);
        var before = DateTimeOffset.UtcNow;
        await reader.RunAsync(db, Ct);
        Assert.All(await StatesAsync(), s => Assert.Equal(DockerState.Unknown, s));
        Assert.All(await db.DockerAssociations.Where(a => a.InactiveAt == null).Select(a => a.LastObservedAt).ToListAsync(Ct),
            at => Assert.True(at >= before));

        // Une liaison active par service : chacune a le sien ; l'ancienne liaison reste sur le premier.
        DockerAssociation Link(string containerId, string connectorId, bool active = true)
        {
            var serviceId = service;
            if (active)
            {
                serviceId = Guid.CreateVersion7();
                db.Services.Add(new Service { Id = serviceId, Name = serviceId.ToString(), NormalizedName = serviceId.ToString().ToUpperInvariant(), Address = "lab.lan" });
            }
            return new DockerAssociation
            {
                Id = Guid.CreateVersion7(), ServiceId = serviceId, ConnectorId = connectorId, ContainerId = containerId, Revision = 1,
                ActiveFrom = DateTimeOffset.UtcNow.AddHours(-1), InactiveAt = active ? null : DateTimeOffset.UtcNow.AddMinutes(-1),
            };
        }

        async Task<DockerState?[]> StatesAsync()
        {
            var states = await db.DockerAssociations.AsNoTracking().Where(a => a.InactiveAt == null)
                .ToDictionaryAsync(a => a.Id, a => a.LastState, Ct);
            return [.. links.Select(l => states[l.Id])];
        }
    }

    [Theory]
    [InlineData("http://connector:8443")]
    [InlineData("https://connector:8443/v1")]
    [InlineData("https://user:secret@connector:8443")]
    [InlineData("https://connector:8443/?x=1")]
    [InlineData("connector:8443")]
    public void An_invalid_connector_url_stops_the_worker_at_startup(string url)
    {
        var settings = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?> { ["HomeOps:Connector:Url"] = url }).Build();
        Assert.Contains("HomeOps:Connector:Url", Assert.Throws<FormatException>(() => ConnectorSettings.From(settings)).Message);
    }

    [Fact]
    public void A_configured_connector_needs_its_certificates_and_is_identified_by_its_authority()
    {
        var url = new Dictionary<string, string?> { ["HomeOps:Connector:Url"] = "https://Connector:8443/" };
        Assert.Contains("ClientCertificate", Assert.Throws<FormatException>(() => ConnectorSettings.From(
            new ConfigurationBuilder().AddInMemoryCollection(url).Build())).Message);
        Assert.Equal("https://connector:8443", new ConnectorSettings(new Uri(url["HomeOps:Connector:Url"]!), null, null, null).Id);
        Assert.Null(ConnectorSettings.From(new ConfigurationBuilder().Build()).Id);
    }
}
