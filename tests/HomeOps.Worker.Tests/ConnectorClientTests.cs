using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using HomeOps.Connector.Tests;
using HomeOps.Data;
using HomeOps.Worker.Docker;

namespace HomeOps.Worker.Tests;

/// <summary>
/// Classement des réponses du connecteur à une commande (spec §10.2, §14.3) : un refus avant journalisation termine
/// l'intervention FAILED ; toute réponse qui laisse un doute sur l'exécution la garde inconnue, à relire dans le journal,
/// jamais renvoyée (REQ-D09). Faux connecteur en TLS 1.3, certificat épinglé : seule la réponse change.
/// </summary>
public sealed partial class ConnectorClientTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;
    private static readonly string Target = new('a', 64);
    private static readonly X509Certificate2 Server = LocalServer.Certificate(DateTimeOffset.UtcNow.AddDays(-1), DateTimeOffset.UtcNow.AddDays(1));
    private static readonly X509Certificate2 Worker = Certificates.Create("homeops-worker", Certificates.ClientAuth);

    private static readonly Intervention Restart = new()
    {
        Id = Guid.CreateVersion7(), ConnectorId = "https://localhost", ContainerId = Target, RequestHash = new byte[32],
        Action = InterventionAction.Restart, State = InterventionState.Running, RequestedAt = DateTimeOffset.UtcNow,
    };

    private static string Problem(int status, string code) => JsonSerializer.Serialize(new { status, code });

    private static string Operation(string state, string? code = null, string? containerId = null, string? containerState = null) =>
        JsonSerializer.Serialize(new { containerId = containerId ?? Target, state, code, containerState });

    public static TheoryData<string, string, InterventionState?, string?, DockerState?> Responses => new()
    {
        // Issue lue dans la réponse : celle du journal, à condition qu'elle porte sur notre conteneur.
        { "200 OK", Operation("SUCCEEDED", containerState: "exited"), InterventionState.Succeeded, null, DockerState.Exited },
        { "200 OK", Operation("FAILED", "texte libre du connecteur"), InterventionState.Failed, "CONNECTOR_ERROR", null },
        { "200 OK", Operation("SUCCEEDED", containerId: new string('b', 64)), InterventionState.Unknown, "JOURNAL_MISMATCH", null },
        // Refus avant journalisation : rien n'a été exécuté.
        { "409 Conflict", Problem(409, "CONTAINER_BUSY"), InterventionState.Failed, "CONTAINER_BUSY", null },
        { "422 Unprocessable Entity", Problem(422, "STOP_TIMEOUT_TOO_LONG"), InterventionState.Failed, "STOP_TIMEOUT_TOO_LONG", null },
        { "503 Service Unavailable", Problem(503, "DOCKER_UNAVAILABLE"), InterventionState.Failed, "DOCKER_UNAVAILABLE", null },
        { "503 Service Unavailable", Problem(503, "JOURNAL_UNAVAILABLE"), InterventionState.Failed, "JOURNAL_UNAVAILABLE", null },
        { "409 Conflict", "{\"code\":\"drop table operation;\"}", InterventionState.Failed, "CONNECTOR_ERROR", null },
        { "403 Forbidden", "pas du JSON", InterventionState.Failed, "CONNECTOR_ERROR", null },
        // Doute sur l'exécution : issue inconnue, relue plus tard dans le journal.
        { "200 OK", Operation("RUNNING"), null, null, null },
        { "202 Accepted", Operation("RUNNING"), null, null, null },
        { "200 OK", "pas du JSON", null, null, null },
        { "500 Internal Server Error", Problem(500, "JOURNAL_UNAVAILABLE"), null, null, null },
        { "500 Internal Server Error", Problem(500, "INTERNAL_ERROR"), null, null, null },
        { "503 Service Unavailable", "", null, null, null },
        { "502 Bad Gateway", "", null, null, null },
    };

    [Theory]
    [MemberData(nameof(Responses))]
    public async Task A_command_fails_only_when_the_connector_proves_nothing_ran(string status, string body, InterventionState? state,
        string? code, DockerState? container)
    {
        await using var server = new LocalServer(Reply(status, body), Server);

        var result = await SubmitAsync(server.Port, Server.ExportCertificatePem());

        Assert.Equal(state is null ? CommandResult.Pending : new CommandResult(CommandStatus.Done, state, code, container), result);
        Assert.Equal(1, server.Connections);
    }

    [Fact]
    public async Task An_unsent_command_fails_and_a_lost_response_stays_unknown()
    {
        // Connexion impossible ou connecteur non épinglé : rien n'est parti.
        int closed;
        using (var listener = new TcpListener(IPAddress.Loopback, 0))
        {
            listener.Start();
            closed = ((IPEndPoint)listener.LocalEndpoint).Port;
        }
        Assert.Equal(CommandResult.Failed("CONNECTOR_UNREACHABLE"), await SubmitAsync(closed, Server.ExportCertificatePem()));
        await using var impostor = new LocalServer(Reply("200 OK", Operation("SUCCEEDED")), Server);
        var other = LocalServer.Certificate(DateTimeOffset.UtcNow.AddDays(-1), DateTimeOffset.UtcNow.AddDays(1));
        Assert.Equal(CommandResult.Failed("CONNECTOR_UNREACHABLE"), await SubmitAsync(impostor.Port, other.ExportCertificatePem()));

        // Requête reçue, connexion fermée sans réponse : peut-être exécutée, donc inconnue.
        await using var silent = new LocalServer(Reply(null), Server);
        Assert.Equal(CommandResult.Pending, await SubmitAsync(silent.Port, Server.ExportCertificatePem()));
        Assert.Equal(1, silent.Connections);
    }

    private static async Task<CommandResult> SubmitAsync(int port, string pinned)
    {
        using var client = new ConnectorClient(DockerTests.Settings(port, Worker, pinned), TimeSpan.FromSeconds(5));
        return await client.SubmitAsync(Restart, Ct);
    }

    /// <summary>Lit la requête entière, corps découpé compris, puis répond ; sans ligne de statut, ferme sans répondre.</summary>
    private static Func<Stream, CancellationToken, Task> Reply(string? statusLine, string body = "") => async (stream, ct) =>
    {
        var request = new StringBuilder();
        var buffer = new byte[4096];
        while (!Complete(request.ToString()))
        {
            var read = await stream.ReadAsync(buffer, ct);
            if (read == 0)
                return;
            request.Append(Encoding.ASCII.GetString(buffer, 0, read));
        }
        if (statusLine is null)
            return;
        var payload = Encoding.UTF8.GetBytes(body);
        await stream.WriteAsync(Encoding.ASCII.GetBytes(
            $"HTTP/1.1 {statusLine}\r\nContent-Type: application/json\r\nContent-Length: {payload.Length}\r\nConnection: close\r\n\r\n"), ct);
        await stream.WriteAsync(payload, ct);
        await stream.FlushAsync(ct);
    };

    private static bool Complete(string request)
    {
        var head = request.IndexOf("\r\n\r\n", StringComparison.Ordinal);
        if (head < 0)
            return false;
        var (headers, body) = (request[..head], request[(head + 4)..]);
        if (headers.Contains("chunked", StringComparison.OrdinalIgnoreCase))
            return body.EndsWith("0\r\n\r\n", StringComparison.Ordinal);
        var length = ContentLength().Match(headers);
        return !length.Success || body.Length >= int.Parse(length.Groups[1].Value);
    }

    [GeneratedRegex(@"Content-Length:\s*(\d+)", RegexOptions.IgnoreCase)]
    private static partial Regex ContentLength();
}
