using System.Net;
using System.Net.Http.Json;
using System.Net.Sockets;
using System.Security.Cryptography.X509Certificates;
using System.Text.Json;
using Microsoft.Data.Sqlite;

namespace HomeOps.Connector.Tests;

/// <summary>Connecteur Docker : identité mTLS, liste des conteneurs, routes, journal et idempotence (REC17, REC20).</summary>
public sealed class ConnectorTests : IAsyncLifetime
{
    static CancellationToken Ct => TestContext.Current.CancellationToken;
    FakeDocker docker = null!;

    public async ValueTask InitializeAsync() => docker = await FakeDocker.StartAsync();
    public async ValueTask DisposeAsync() => await docker.DisposeAsync();

    static async Task<(string State, string? Code)> Result(HttpResponseMessage response)
    {
        var json = await response.Content.ReadFromJsonAsync<JsonElement>(Ct);
        return (json.GetProperty("state").GetString()!, json.GetProperty("code").GetString());
    }

    static async Task<string?> Code(HttpResponseMessage response) =>
        (await response.Content.ReadFromJsonAsync<JsonElement>(Ct)).GetProperty("code").GetString();

    [Fact]
    public async Task Only_the_pinned_client_certificate_reaches_the_api()
    {
        var container = docker.Add();
        await using var host = await ConnectorHost.StartAsync(docker, [container.Id]);
        var path = $"/v1/containers/{container.Id}/state";

        using (var anonymous = host.CreateClient(null))
            await Assert.ThrowsAnyAsync<HttpRequestException>(() => anonymous.GetAsync(path, Ct));
        using (var stranger = host.CreateClient(Certificates.Create("homeops-worker", Certificates.ClientAuth)))
            await Assert.ThrowsAnyAsync<HttpRequestException>(() => stranger.GetAsync(path, Ct));
        using var worker = host.CreateClient(host.Client);
        Assert.Equal(HttpStatusCode.OK, (await worker.GetAsync(path, Ct)).StatusCode);
    }

    /// <summary>Certificat client forgé dont l'émetteur est annoncé (AIA) sur un écouteur local qui compte les connexions.</summary>
    static (X509Certificate2 Forged, Func<int> Connections, IDisposable Listener) ForgedClient()
    {
        var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var connections = 0;
        _ = Task.Run(async () =>
        {
            while (true)
            {
                using var client = await listener.AcceptTcpClientAsync();
                Interlocked.Increment(ref connections);
            }
        });
        var issuer = Certificates.Create("unknown-ca", Certificates.ClientAuth, configure: r =>
            r.CertificateExtensions.Add(new X509BasicConstraintsExtension(true, false, 0, true)));
        var aia = $"http://127.0.0.1:{((IPEndPoint)listener.LocalEndpoint).Port}/ca.cer";
        var forged = Certificates.Create("homeops-worker", Certificates.ClientAuth, issuer, r =>
            r.CertificateExtensions.Add(new X509AuthorityInformationAccessExtension(null, [aia])));
        return (forged, () => Volatile.Read(ref connections), listener);
    }

    [Fact]
    public void The_client_chain_policy_never_fetches_an_issuer_or_a_revocation_list()
    {
        var (forged, connections, listener) = ForgedClient();
        using (listener)
        using (var chain = new X509Chain { ChainPolicy = ConnectorApp.ChainPolicy() })
            Assert.False(chain.Build(forged));
        Assert.Equal(0, connections());
    }

    // Sous Windows, SChannel cherche lui-même l'émetteur du certificat reçu (constaté pour ANO-016) : la preuve de bout en
    // bout se fait sous Linux, plateforme du connecteur et de la CI.
    [Fact]
    public async Task An_unknown_client_certificate_never_makes_the_connector_fetch_its_issuer()
    {
        Assert.SkipUnless(OperatingSystem.IsLinux(), "SChannel télécharge l'AIA indépendamment de la politique de .NET.");
        var (forged, connections, listener) = ForgedClient();
        using var _ = listener;
        await using var host = await ConnectorHost.StartAsync(docker, []);

        using var client = host.CreateClient(forged);
        await Assert.ThrowsAnyAsync<HttpRequestException>(() => client.GetAsync("/v1/operations/" + Guid.NewGuid(), Ct));
        await Task.Delay(500, Ct);
        Assert.Equal(0, connections());
    }

    [Fact]
    public async Task The_api_is_only_served_over_mtls_and_readiness_only_in_clear()
    {
        var container = docker.Add();
        await using var host = await ConnectorHost.StartAsync(docker, [container.Id]);
        using var plain = new HttpClient { BaseAddress = host.Health };
        using var worker = host.CreateClient(host.Client);

        Assert.Equal(HttpStatusCode.OK, (await plain.GetAsync("/health/ready", Ct)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await plain.GetAsync($"/v1/containers/{container.Id}/state", Ct)).StatusCode);
        using var forgedHost = new HttpRequestMessage(HttpMethod.Get, $"/v1/containers/{container.Id}/state");
        forgedHost.Headers.Host = host.Api.Authority;
        Assert.Equal(HttpStatusCode.NotFound, (await plain.SendAsync(forgedHost, Ct)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await worker.GetAsync("/health/ready", Ct)).StatusCode);
    }

    [Fact]
    public async Task Readiness_requires_the_frozen_docker_api_version()
    {
        await using var host = await ConnectorHost.StartAsync(docker, []);
        using var plain = new HttpClient { BaseAddress = host.Health };
        docker.MinApiVersion = "1.45";
        Assert.Equal(HttpStatusCode.ServiceUnavailable, (await plain.GetAsync("/health/ready", Ct)).StatusCode);
    }

    [Fact]
    public async Task The_state_of_an_allowed_container_is_minimal()
    {
        var container = docker.Add(c => c.Health = "healthy");
        await using var host = await ConnectorHost.StartAsync(docker, [container.Id]);
        using var worker = host.CreateClient(host.Client);

        var body = await worker.GetStringAsync($"/v1/containers/{container.Id}/state", Ct);
        var json = JsonDocument.Parse(body).RootElement;
        Assert.Equal(["state", "health", "observedAt"], json.EnumerateObject().Select(p => p.Name));
        Assert.Equal("running", json.GetProperty("state").GetString());
        Assert.Equal("healthy", json.GetProperty("health").GetString());
        Assert.EndsWith("Z", json.GetProperty("observedAt").GetString());
        Assert.DoesNotContain("hunter2", body);
    }

    [Fact]
    public async Task Containers_outside_the_list_or_needed_by_homeops_are_refused()
    {
        var outside = docker.Add();
        var homeops = docker.Add(c => c.Labels[DockerEngine.ProtectedLabel] = "web");
        var missing = new FakeContainer();
        await using var host = await ConnectorHost.StartAsync(docker, [homeops.Id, missing.Id]);
        using var worker = host.CreateClient(host.Client);

        async Task Refused(string id, HttpStatusCode status, string code)
        {
            var response = await worker.GetAsync($"/v1/containers/{id}/state", Ct);
            Assert.Equal(status, response.StatusCode);
            Assert.Equal(code, await Code(response));
        }
        await Refused(outside.Id, HttpStatusCode.Forbidden, "CONTAINER_NOT_ALLOWED");
        await Refused(homeops.Id[..12], HttpStatusCode.Forbidden, "CONTAINER_NOT_ALLOWED"); // préfixe : jamais résolu
        await Refused(homeops.Id, HttpStatusCode.Forbidden, "CONTAINER_PROTECTED");
        await Refused(missing.Id, HttpStatusCode.NotFound, "CONTAINER_NOT_FOUND");
        var operation = await ConnectorHost.PostOperation(worker, Guid.NewGuid(), homeops.Id, "restart");
        Assert.Equal("CONTAINER_PROTECTED", await Code(operation));
        var outsideOperation = await ConnectorHost.PostOperation(worker, Guid.NewGuid(), outside.Id, "restart");
        Assert.Equal("CONTAINER_NOT_ALLOWED", await Code(outsideOperation));
        Assert.Empty(docker.Actions);
    }

    [Fact]
    public async Task Routes_and_methods_outside_the_private_api_are_refused()
    {
        var container = docker.Add();
        await using var host = await ConnectorHost.StartAsync(docker, [container.Id]);
        using var worker = host.CreateClient(host.Client);

        Assert.Equal(HttpStatusCode.NotFound, (await worker.GetAsync($"/v1/containers/{container.Id}/json", Ct)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await worker.PostAsync($"/v1/containers/{container.Id}/exec", null, Ct)).StatusCode);
        Assert.Equal(HttpStatusCode.MethodNotAllowed, (await worker.DeleteAsync($"/v1/containers/{container.Id}/state", Ct)).StatusCode);
        Assert.Empty(docker.Actions);
    }

    [Theory]
    [InlineData("kill", null)]
    [InlineData("restart", "abc")]
    [InlineData("restart", "0000000000000000000000000000000000000000000000000000000000000000\n")]
    public async Task Invalid_requests_are_rejected_before_any_docker_call(string action, string? hash)
    {
        var container = docker.Add();
        await using var host = await ConnectorHost.StartAsync(docker, [container.Id]);
        using var worker = host.CreateClient(host.Client);

        var response = await ConnectorHost.PostOperation(worker, Guid.NewGuid(), container.Id, action, hash);
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await ConnectorHost.PostOperation(worker, Guid.Empty, container.Id, "restart")).StatusCode);
        Assert.Empty(docker.Actions);
    }

    [Fact]
    public async Task An_operation_is_executed_once_and_then_only_read_from_the_journal()
    {
        var container = docker.Add(c => c.State = "exited");
        await using var host = await ConnectorHost.StartAsync(docker, [container.Id]);
        using var worker = host.CreateClient(host.Client);
        var id = Guid.NewGuid();

        var first = await ConnectorHost.PostOperation(worker, id, container.Id, "start");
        Assert.Equal(HttpStatusCode.OK, first.StatusCode);
        Assert.Equal(("SUCCEEDED", null), await Result(first));
        Assert.Equal($"start {container.Id}", docker.Actions.Single()); // ni délai imposé ni autre paramètre
        var replay = await ConnectorHost.PostOperation(worker, id, container.Id, "start");
        Assert.Equal(("SUCCEEDED", null), await Result(replay));
        Assert.Equal(("SUCCEEDED", null), await Result(await worker.GetAsync($"/v1/operations/{id}", Ct)));
        var conflict = await ConnectorHost.PostOperation(worker, id, container.Id, "start", new string('0', 64));
        Assert.Equal(HttpStatusCode.Conflict, conflict.StatusCode);
        Assert.Equal("IDEMPOTENCY_CONFLICT", await Code(conflict));
        Assert.Equal(HttpStatusCode.NotFound, (await worker.GetAsync($"/v1/operations/{Guid.NewGuid()}", Ct)).StatusCode);
        Assert.Single(docker.Actions);
    }

    [Fact]
    public async Task A_missing_operation_comes_with_the_creation_date_of_the_journal_kept_across_restarts()
    {
        var container = docker.Add();
        static async Task<DateTimeOffset> JournalSince(HttpResponseMessage response)
        {
            Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
            var json = await response.Content.ReadFromJsonAsync<JsonElement>(Ct);
            Assert.Equal("OPERATION_NOT_FOUND", json.GetProperty("code").GetString());
            return json.GetProperty("journalSince").GetDateTimeOffset();
        }
        var before = DateTimeOffset.UtcNow.AddSeconds(-1);
        DateTimeOffset since;
        string directory;
        await using (var first = await ConnectorHost.StartAsync(docker, [container.Id]))
        {
            directory = first.Directory;
            using var worker = first.CreateClient(first.Client);
            since = await JournalSince(await worker.GetAsync($"/v1/operations/{Guid.NewGuid()}", Ct));
        }
        Assert.InRange(since, before, DateTimeOffset.UtcNow);

        // Journal conservé au redémarrage : même date ; seul un journal recréé en change.
        await using var host = await ConnectorHost.StartAsync(docker, [container.Id], directory);
        using var client = host.CreateClient(host.Client);
        Assert.Equal(since, await JournalSince(await client.GetAsync($"/v1/operations/{Guid.NewGuid()}", Ct)));
    }

    /// <summary>
    /// REQ-B04, REC29 : la copie du journal suit chaque écriture ; posée seule sur un hôte neuf, elle rend l'issue d'une
    /// opération ancienne sans la réexécuter, avec la date de création d'origine.
    /// </summary>
    [Fact]
    public async Task The_journal_copy_restores_past_operations_without_replaying_them()
    {
        var container = docker.Add(c => c.State = "exited");
        var id = Guid.NewGuid();
        async Task<string?> Since(HttpClient client) => (await (await client.GetAsync($"/v1/operations/{Guid.NewGuid()}", Ct))
            .Content.ReadFromJsonAsync<JsonElement>(Ct)).GetProperty("journalSince").GetString();
        string copy;
        string? since;
        await using (var lost = await ConnectorHost.StartAsync(docker, [container.Id]))
        {
            using var worker = lost.CreateClient(lost.Client);
            Assert.Equal(("SUCCEEDED", null), await Result(await ConnectorHost.PostOperation(worker, id, container.Id, "start")));
            since = await Since(worker);
            copy = Path.Combine(lost.Directory, "journal-copy.db");
            Assert.Equal(copy, lost.App.Services.GetRequiredService<Journal>().CopyPath);
        }

        var restored = Directory.CreateTempSubdirectory("homeops-connector-").FullName;
        File.Copy(copy, Path.Combine(restored, "journal.db"));
        await using var host = await ConnectorHost.StartAsync(docker, [container.Id], restored);
        using var client = host.CreateClient(host.Client);
        Assert.Equal(("SUCCEEDED", null), await Result(await client.GetAsync($"/v1/operations/{id}", Ct)));
        Assert.Equal(("SUCCEEDED", null), await Result(await ConnectorHost.PostOperation(client, id, container.Id, "start")));
        Assert.Equal(since, await Since(client));
        Assert.Single(docker.Actions);
    }

    /// <summary>
    /// REQ-B04 : la copie connaît l'opération avant que Docker l'exécute ; posée seule, cette copie la rend UNKNOWN, jamais
    /// rejouée ni déclarée non reçue.
    /// </summary>
    [Fact]
    public async Task The_journal_copy_knows_an_operation_before_docker_runs_it()
    {
        var container = docker.Add(c => c.State = "exited");
        var id = Guid.NewGuid();
        var saved = Path.Combine(Directory.CreateTempSubdirectory("homeops-connector-").FullName, "journal.db");
        await using (var lost = await ConnectorHost.StartAsync(docker, [container.Id]))
        {
            docker.Respond = (c, _) =>
            {
                File.Copy(Path.Combine(lost.Directory, "journal-copy.db"), saved); // sauvegarde prise pendant l'action
                c.State = "running";
                return Task.FromResult(204);
            };
            using var worker = lost.CreateClient(lost.Client);
            Assert.Equal(("SUCCEEDED", null), await Result(await ConnectorHost.PostOperation(worker, id, container.Id, "start")));
        }
        docker.Respond = null;

        await using var host = await ConnectorHost.StartAsync(docker, [container.Id], Path.GetDirectoryName(saved));
        using var client = host.CreateClient(host.Client);
        Assert.Equal(("UNKNOWN", "CONNECTOR_INTERRUPTED"), await Result(await client.GetAsync($"/v1/operations/{id}", Ct)));
        Assert.Single(docker.Actions);
    }

    [Fact]
    public async Task A_container_runs_one_operation_at_a_time()
    {
        var container = docker.Add();
        var release = new TaskCompletionSource();
        docker.Respond = async (c, _) => { await release.Task; return 204; };
        await using var host = await ConnectorHost.StartAsync(docker, [container.Id]);
        using var worker = host.CreateClient(host.Client);
        var id = Guid.NewGuid();

        var running = ConnectorHost.PostOperation(worker, id, container.Id, "restart");
        while (docker.Actions.IsEmpty)
            await Task.Delay(20, Ct);
        var replay = await ConnectorHost.PostOperation(worker, id, container.Id, "restart");
        Assert.Equal(HttpStatusCode.Accepted, replay.StatusCode);
        Assert.Equal(("RUNNING", null), await Result(replay));
        var other = await ConnectorHost.PostOperation(worker, Guid.NewGuid(), container.Id, "stop");
        Assert.Equal(HttpStatusCode.Conflict, other.StatusCode);
        Assert.Equal("CONTAINER_BUSY", await Code(other));
        release.SetResult();
        Assert.Equal(("SUCCEEDED", null), await Result(await running));
        Assert.Single(docker.Actions);
    }

    [Fact]
    public async Task Two_simultaneous_submissions_of_one_operation_execute_it_once()
    {
        var container = docker.Add();
        docker.InspectDelay = TimeSpan.FromMilliseconds(300); // les deux demandes passent la relecture avant l'écriture
        await using var host = await ConnectorHost.StartAsync(docker, [container.Id]);
        using var worker = host.CreateClient(host.Client);
        var id = Guid.NewGuid();

        var responses = await Task.WhenAll(
            ConnectorHost.PostOperation(worker, id, container.Id, "restart"),
            ConnectorHost.PostOperation(worker, id, container.Id, "restart"));
        Assert.All(responses, r => Assert.Contains(r.StatusCode, new[] { HttpStatusCode.OK, HttpStatusCode.Accepted }));
        Assert.Single(docker.Actions);
    }

    [Fact]
    public async Task A_container_whose_clean_stop_exceeds_the_deadline_is_refused_before_any_command()
    {
        var container = docker.Add(c => c.StopTimeout = 60);
        await using var host = await ConnectorHost.StartAsync(docker, [container.Id]);
        using var worker = host.CreateClient(host.Client);

        var stop = await ConnectorHost.PostOperation(worker, Guid.NewGuid(), container.Id, "stop");
        Assert.Equal(HttpStatusCode.UnprocessableEntity, stop.StatusCode);
        Assert.Equal("STOP_TIMEOUT_TOO_LONG", await Code(stop));
        Assert.Equal(("SUCCEEDED", null), await Result(await ConnectorHost.PostOperation(worker, Guid.NewGuid(), container.Id, "start")));
        Assert.Equal($"start {container.Id}", docker.Actions.Single());
    }

    [Theory]
    [InlineData("start", 500, 0, 25, "FAILED", "DOCKER_ERROR")]
    [InlineData("stop", 204, 0, 25, "FAILED", "UNEXPECTED_STATE")] // arrêt accepté mais conteneur toujours en marche
    [InlineData("start", 204, 3000, 1, "UNKNOWN", "DOCKER_NO_RESPONSE")] // échéance dépassée après l'envoi
    [InlineData("stop", 204, 8000, 6, "UNKNOWN", "DOCKER_NO_RESPONSE")] // arrêt admis (1 + 5 s), Docker muet au-delà
    public async Task Docker_outcomes_are_classified_without_guessing(string action, int status, int delayMs, int deadlineSeconds,
        string state, string code)
    {
        var container = docker.Add(c => c.StopTimeout = 1); // arrêt propre de 1 s : admis dans chaque échéance testée
        docker.Respond = async (_, _) => { await Task.Delay(delayMs); return status; };
        await using var host = await ConnectorHost.StartAsync(docker, [container.Id], actionTimeoutSeconds: deadlineSeconds);
        using var worker = host.CreateClient(host.Client);

        Assert.Equal((state, code), await Result(await ConnectorHost.PostOperation(worker, Guid.NewGuid(), container.Id, action)));
    }

    [Fact]
    public async Task A_command_that_cannot_reach_the_socket_was_not_sent()
    {
        var options = new ConnectorOptions
        {
            Allowlist = new HashSet<string>(), Clients = new HashSet<string>(), Journal = "", ActionTimeout = TimeSpan.FromSeconds(1),
            DockerSocket = Path.Combine(Path.GetTempPath(), "absent.sock"),
        };
        using var engine = new DockerEngine(options);
        var error = await Assert.ThrowsAnyAsync<Exception>(() => engine.RunAsync(new string('a', 64), "start", Ct));
        Assert.True(DockerEngine.NotSent(error));
    }

    [Fact]
    public async Task An_operation_interrupted_by_a_crash_becomes_unknown_and_is_never_replayed()
    {
        var container = docker.Add();
        var id = Guid.NewGuid();
        string directory;
        await using (var crashed = await ConnectorHost.StartAsync(docker, [container.Id]))
        {
            directory = crashed.Directory;
            var journal = crashed.App.Services.GetRequiredService<Journal>();
            Assert.Equal(StartResult.Started, journal.TryStart(new Operation(id, container.Id, "restart", new string('1', 64),
                "RUNNING", null, null, DateTime.UtcNow, null)));
        }

        await using var host = await ConnectorHost.StartAsync(docker, [container.Id], directory);
        using var worker = host.CreateClient(host.Client);
        Assert.Equal(("UNKNOWN", "CONNECTOR_INTERRUPTED"), await Result(await worker.GetAsync($"/v1/operations/{id}", Ct)));
        var replay = await ConnectorHost.PostOperation(worker, id, container.Id, "restart", new string('1', 64));
        Assert.Equal(("UNKNOWN", "CONNECTOR_INTERRUPTED"), await Result(replay));
        Assert.Empty(docker.Actions);
    }

    [Fact]
    public async Task A_running_operation_whose_result_was_never_written_becomes_unknown_after_its_budget()
    {
        var container = docker.Add();
        await using var host = await ConnectorHost.StartAsync(docker, [container.Id]);
        var journal = host.App.Services.GetRequiredService<Journal>();
        var id = Guid.NewGuid();
        journal.TryStart(new Operation(id, container.Id, "stop", new string('1', 64), "RUNNING", null, null,
            DateTime.UtcNow - Journal.Stale - TimeSpan.FromSeconds(1), null));
        using var worker = host.CreateClient(host.Client);

        Assert.Equal(("UNKNOWN", "CONNECTOR_INTERRUPTED"), await Result(await worker.GetAsync($"/v1/operations/{id}", Ct)));
        Assert.Equal(("SUCCEEDED", null), await Result(await ConnectorHost.PostOperation(worker, Guid.NewGuid(), container.Id, "restart")));
    }

    [Fact]
    public async Task A_journal_failure_answers_a_problem_before_any_command()
    {
        var container = docker.Add();
        await using var host = await ConnectorHost.StartAsync(docker, [container.Id]);
        await using (var connection = new SqliteConnection($"Data Source={host.JournalPath}"))
        {
            connection.Open();
            using var drop = connection.CreateCommand();
            drop.CommandText = "DROP TABLE operation";
            drop.ExecuteNonQuery();
        }
        using var worker = host.CreateClient(host.Client);

        var response = await ConnectorHost.PostOperation(worker, Guid.NewGuid(), container.Id, "restart");
        Assert.Equal(HttpStatusCode.ServiceUnavailable, response.StatusCode);
        Assert.Equal("application/problem+json", response.Content.Headers.ContentType?.MediaType);
        Assert.Equal("JOURNAL_UNAVAILABLE", await Code(response));
        Assert.Empty(docker.Actions);
    }

    [Fact]
    public async Task Finished_operations_are_kept_30_days_and_uncertain_ones_are_never_purged()
    {
        var container = docker.Add();
        await using var host = await ConnectorHost.StartAsync(docker, [container.Id]);
        var old = DateTime.UtcNow.AddDays(-31).ToString("O");
        var recent = DateTime.UtcNow.AddDays(-29).ToString("O");
        await using (var connection = new SqliteConnection($"Data Source={host.JournalPath}"))
        {
            connection.Open();
            using var insert = connection.CreateCommand();
            insert.CommandText = $"""
                INSERT INTO operation VALUES ('old-done', '{container.Id}', 'start', 'h', 'SUCCEEDED', NULL, NULL, '{old}', '{old}');
                INSERT INTO operation VALUES ('old-failed', '{container.Id}', 'start', 'h', 'FAILED', 'DOCKER_ERROR', NULL, '{old}', '{old}');
                INSERT INTO operation VALUES ('old-unknown', '{container.Id}', 'start', 'h', 'UNKNOWN', 'DOCKER_NO_RESPONSE', NULL, '{old}', '{old}');
                INSERT INTO operation VALUES ('recent-done', '{container.Id}', 'start', 'h', 'SUCCEEDED', NULL, NULL, '{recent}', '{recent}');
                """;
            insert.ExecuteNonQuery();
        }
        using var worker = host.CreateClient(host.Client);

        await ConnectorHost.PostOperation(worker, Guid.NewGuid(), container.Id, "restart");
        await using var check = new SqliteConnection($"Data Source={host.JournalPath}");
        check.Open();
        using var select = check.CreateCommand();
        select.CommandText = "SELECT operation_id FROM operation WHERE operation_id NOT LIKE '%-%-%-%-%' ORDER BY operation_id";
        using var reader = select.ExecuteReader();
        var kept = new List<string>();
        while (reader.Read())
            kept.Add(reader.GetString(0));
        Assert.Equal(["old-unknown", "recent-done"], kept);
    }

    [Theory]
    [InlineData("0123", "ligne 2")]
    [InlineData("ABCDEF0123456789ABCDEF0123456789ABCDEF0123456789ABCDEF0123456789", "ligne 2")]
    public void The_allowlist_only_accepts_full_identifiers(string line, string error)
    {
        var directory = Directory.CreateTempSubdirectory("homeops-allowlist-").FullName;
        File.WriteAllLines(Path.Combine(directory, "allowlist"), ["# commentaire", line]);
        var config = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["Connector:Allowlist"] = Path.Combine(directory, "allowlist"),
        }).Build();
        Assert.Contains(error, Assert.Throws<InvalidOperationException>(() => ConnectorOptions.Load(config)).Message);
    }
}
