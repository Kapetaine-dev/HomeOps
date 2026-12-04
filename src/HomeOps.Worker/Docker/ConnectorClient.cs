using System.Net;
using System.Net.Http.Json;
using System.Net.Security;
using System.Security.Authentication;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text.Json;
using System.Text.RegularExpressions;
using HomeOps.Data;
using HomeOps.Data.Docker;

namespace HomeOps.Worker.Docker;

public enum ReadingOutcome { Allowed, Refused, Failed }

/// <summary>Réponse sur un conteneur : autorisé avec son état, refusé par le connecteur, ou sans réponse exploitable (code nettoyé).</summary>
public sealed record ContainerReading(ReadingOutcome Outcome, DockerState? State = null, string? Code = null);

public enum CommandStatus { Done, Pending, Missing, Unreachable }

/// <summary>
/// Issue d'une commande ou de sa relecture : finale (Done, avec l'état du conteneur s'il est connu), encore inconnue
/// (Pending : en cours, réponse perdue, journal du connecteur indisponible), absente du journal (Missing) ou journal
/// illisible (Unreachable).
/// </summary>
public sealed record CommandResult(CommandStatus Status, InterventionState? State = null, string? Code = null, DockerState? Container = null)
{
    public static readonly CommandResult Pending = new(CommandStatus.Pending);
    public static CommandResult Failed(string code) => new(CommandStatus.Done, InterventionState.Failed, code);
}

/// <summary>
/// Client du connecteur (spec §4.2, §14.4) : mTLS en TLS 1.3, certificat du connecteur épinglé, sans téléchargement
/// d'émetteur ni contrôle de révocation (même leçon qu'ANO-016), sans proxy ni redirection, comme les sondes. Seul le worker
/// l'utilise : le Web ne joint jamais le connecteur.
/// </summary>
public sealed partial class ConnectorClient : IDisposable
{
    public static readonly TimeSpan Timeout = TimeSpan.FromSeconds(Associations.TimeoutSeconds);
    private static readonly string[] Refusals = ["CONTAINER_NOT_ALLOWED", "CONTAINER_PROTECTED", "CONTAINER_NOT_FOUND"];

    private readonly HttpClient? http;
    private readonly X509Certificate2? client;
    private readonly TimeSpan commandTimeout;

    public string? Id { get; }

    /// <param name="commandTimeout">Délai d'une commande, 30 s par défaut (spec §10.2) ; réduit par les tests.</param>
    public ConnectorClient(ConnectorSettings settings, TimeSpan? commandTimeout = null)
    {
        this.commandTimeout = commandTimeout ?? Interventions.CommandTimeout;
        if (settings.Url is null)
            return;
        Id = settings.Id;
        try
        {
            using var pem = X509Certificate2.CreateFromPemFile(settings.ClientCertificate!, settings.ClientKey);
            // Clé réimportée : SChannel (Windows) n'authentifie le client qu'avec une clé persistée.
            client = X509CertificateLoader.LoadPkcs12(pem.Export(X509ContentType.Pkcs12), null);
        }
        catch (CryptographicException e)
        {
            throw new FormatException(ConnectorSettings.Invalid("ClientKey", "la clé PEM du certificat client").Message, e);
        }
        var servers = new X509Certificate2Collection();
        try
        {
            servers.ImportFromPemFile(settings.ServerCertificate!);
        }
        catch (CryptographicException e)
        {
            throw new FormatException(ConnectorSettings.Invalid("ServerCertificate", "le certificat PEM du connecteur").Message, e);
        }
        if (servers.Count == 0)
            throw ConnectorSettings.Invalid("ServerCertificate", "le certificat PEM du connecteur");
        // Plusieurs certificats admis pour une rotation, chacun dans sa période de validité.
        var pinned = servers.ToDictionary(c => c.GetCertHashString(HashAlgorithmName.SHA256), c => (c.NotBefore, c.NotAfter));
        var handler = new SocketsHttpHandler
        {
            UseProxy = false,
            AllowAutoRedirect = false,
            SslOptions = new SslClientAuthenticationOptions
            {
                EnabledSslProtocols = SslProtocols.Tls13,
                ClientCertificateContext = SslStreamCertificateContext.Create(client, null, offline: true),
                CertificateRevocationCheckMode = X509RevocationMode.NoCheck,
                CertificateChainPolicy = new X509ChainPolicy { DisableCertificateDownloads = true, RevocationMode = X509RevocationMode.NoCheck },
                RemoteCertificateValidationCallback = (_, certificate, _, _) =>
                    certificate is not null && pinned.TryGetValue(certificate.GetCertHashString(HashAlgorithmName.SHA256), out var validity)
                    && validity.NotBefore <= DateTime.Now && DateTime.Now <= validity.NotAfter,
            },
        };
        // Délai propre à chaque appel : lecture 5 s, commande 30 s.
        http = new HttpClient(handler)
        {
            BaseAddress = settings.Url, Timeout = System.Threading.Timeout.InfiniteTimeSpan, MaxResponseContentBufferSize = 64 * 1024,
        };
    }

    /// <summary>État d'un conteneur autorisé ; un état que HomeOps ne connaît pas est lu comme inconnu.</summary>
    public async Task<ContainerReading> ReadAsync(string containerId, CancellationToken stopping)
    {
        if (http is null)
            return new ContainerReading(ReadingOutcome.Failed, Code: Associations.NotConfigured);
        using var timeout = Deadline(stopping, Timeout);
        try
        {
            using var response = await http.GetAsync($"v1/containers/{containerId}/state", timeout.Token);
            if (response.IsSuccessStatusCode)
            {
                var view = await response.Content.ReadFromJsonAsync<View>(timeout.Token);
                return new ContainerReading(ReadingOutcome.Allowed, DockerStateOf(view?.State) ?? DockerState.Unknown);
            }
            var code = await CodeAsync(response, timeout.Token);
            return code is not null && Refusals.Contains(code)
                ? new ContainerReading(ReadingOutcome.Refused, Code: code)
                : new ContainerReading(ReadingOutcome.Failed, Code: code ?? "CONNECTOR_ERROR");
        }
        catch (OperationCanceledException) when (!stopping.IsCancellationRequested)
        {
            return new ContainerReading(ReadingOutcome.Failed, Code: "CONNECTOR_RESPONSE_TIMEOUT");
        }
        catch (HttpRequestException)
        {
            return new ContainerReading(ReadingOutcome.Failed, Code: "CONNECTOR_UNREACHABLE");
        }
        catch (Exception e) when (e is JsonException or NotSupportedException)
        {
            return new ContainerReading(ReadingOutcome.Failed, Code: "CONNECTOR_ERROR");
        }
    }

    /// <summary>
    /// Envoie une commande (POST /v1/operations) et attend son résultat 30 s au plus. Un refus avant journalisation, ou une
    /// connexion impossible avant tout envoi, la termine FAILED ; un délai dépassé, une réponse perdue ou un journal
    /// indisponible laissent l'issue inconnue, à relire dans le journal : jamais de second envoi (REQ-D09).
    /// </summary>
    public async Task<CommandResult> SubmitAsync(Intervention intervention, CancellationToken stopping)
    {
        if (http is null)
            return CommandResult.Failed(Associations.NotConfigured);
        using var timeout = Deadline(stopping, commandTimeout);
        try
        {
            using var response = await http.PostAsJsonAsync("v1/operations", new
            {
                operationId = intervention.Id,
                containerId = intervention.ContainerId,
                action = EnumNames<InterventionAction>.Write(intervention.Action).ToLowerInvariant(),
                requestHash = Convert.ToHexStringLower(intervention.RequestHash),
            }, timeout.Token);
            if (response.StatusCode == HttpStatusCode.OK)
                return Result(await response.Content.ReadFromJsonAsync<OperationView>(timeout.Token), intervention.ContainerId);
            if (response.StatusCode == HttpStatusCode.Accepted)
                return CommandResult.Pending;
            var code = await CodeAsync(response, timeout.Token);
            // 4xx, Docker ou journal illisibles (503) : refus avant journalisation, rien n'a été exécuté. Autre 5xx, dont le
            // 500 d'un résultat non journalisé après l'appel à Docker : issue inconnue.
            return (int)response.StatusCode < 500
                || response.StatusCode == HttpStatusCode.ServiceUnavailable && code is "DOCKER_UNAVAILABLE" or "JOURNAL_UNAVAILABLE"
                ? CommandResult.Failed(code ?? "CONNECTOR_ERROR")
                : CommandResult.Pending;
        }
        catch (HttpRequestException e) when (e.HttpRequestError is HttpRequestError.ConnectionError
            or HttpRequestError.SecureConnectionError or HttpRequestError.NameResolutionError)
        {
            return CommandResult.Failed("CONNECTOR_UNREACHABLE");
        }
        catch (Exception e) when (e is OperationCanceledException or HttpRequestException or JsonException or NotSupportedException
            && !stopping.IsCancellationRequested)
        {
            return CommandResult.Pending;
        }
    }

    /// <summary>
    /// Relit une opération dans le journal du connecteur (GET /v1/operations/{id}), sans jamais la rejouer. Absente d'un
    /// journal créé avant la demande, elle n'a pas été reçue ; d'un journal recréé depuis (volume perdu), l'absence ne prouve
    /// rien : issue invérifiable (spec §19.1 : « UNKNOWN si impossible »).
    /// </summary>
    public async Task<CommandResult> FindAsync(Intervention intervention, CancellationToken stopping)
    {
        if (http is null)
            return new CommandResult(CommandStatus.Unreachable);
        using var timeout = Deadline(stopping, Timeout);
        try
        {
            using var response = await http.GetAsync($"v1/operations/{intervention.Id}", timeout.Token);
            if (response.StatusCode == HttpStatusCode.OK)
                return Result(await response.Content.ReadFromJsonAsync<OperationView>(timeout.Token), intervention.ContainerId);
            if (response.StatusCode != HttpStatusCode.NotFound || await ProblemAsync(response, timeout.Token) is not ("OPERATION_NOT_FOUND", var since))
                return new CommandResult(CommandStatus.Unreachable);
            return since <= intervention.RequestedAt
                ? new CommandResult(CommandStatus.Missing)
                : new CommandResult(CommandStatus.Done, InterventionState.Unknown, Interventions.JournalReset);
        }
        catch (Exception e) when (e is OperationCanceledException or HttpRequestException or JsonException or NotSupportedException
            && !stopping.IsCancellationRequested)
        {
            return new CommandResult(CommandStatus.Unreachable);
        }
    }

    /// <summary>Opération du journal : RUNNING reste inconnue ; une opération d'un autre conteneur n'est pas la nôtre.</summary>
    private static CommandResult Result(OperationView? view, string containerId)
    {
        var code = view?.Code is { } c && CodeFormat().IsMatch(c) ? c : null;
        return view switch
        {
            { ContainerId: var id } when id != containerId => new(CommandStatus.Done, InterventionState.Unknown, "JOURNAL_MISMATCH"),
            { State: "SUCCEEDED" } => new(CommandStatus.Done, InterventionState.Succeeded, null, DockerStateOf(view.ContainerState)),
            { State: "FAILED" } => new(CommandStatus.Done, InterventionState.Failed, code ?? "CONNECTOR_ERROR", DockerStateOf(view.ContainerState)),
            { State: "UNKNOWN" } => new(CommandStatus.Done, InterventionState.Unknown, code ?? "CONNECTOR_ERROR"),
            _ => CommandResult.Pending,
        };
    }

    private static DockerState? DockerStateOf(string? name) => name is not null && EnumNames<DockerState>.TryRead(name, out var state) ? state : null;

    private static CancellationTokenSource Deadline(CancellationToken stopping, TimeSpan delay)
    {
        var timeout = CancellationTokenSource.CreateLinkedTokenSource(stopping);
        timeout.CancelAfter(delay);
        return timeout;
    }

    private static async Task<string?> CodeAsync(HttpResponseMessage response, CancellationToken ct) => (await ProblemAsync(response, ct)).Code;

    /// <summary>
    /// Code du Problem Details, seulement s'il a la forme d'un code : jamais un texte libre du connecteur ; date de création
    /// du journal pour une opération absente.
    /// </summary>
    private static async Task<(string? Code, DateTimeOffset? JournalSince)> ProblemAsync(HttpResponseMessage response, CancellationToken ct)
    {
        try
        {
            using var json = await JsonDocument.ParseAsync(await response.Content.ReadAsStreamAsync(ct), cancellationToken: ct);
            var root = json.RootElement;
            if (root.ValueKind != JsonValueKind.Object)
                return default;
            var code = root.TryGetProperty("code", out var c) && c.ValueKind == JsonValueKind.String && CodeFormat().IsMatch(c.GetString()!)
                ? c.GetString() : null;
            var since = root.TryGetProperty("journalSince", out var s) && s.ValueKind == JsonValueKind.String && s.TryGetDateTimeOffset(out var d)
                ? d : (DateTimeOffset?)null;
            return (code, since);
        }
        catch (JsonException)
        {
            return default;
        }
    }

    [GeneratedRegex(@"^[A-Z_]{1,64}\z")]
    private static partial Regex CodeFormat();

    private sealed record View(string? State);

    private sealed record OperationView(string? ContainerId, string? State, string? Code, string? ContainerState);

    public void Dispose()
    {
        http?.Dispose();
        client?.Dispose();
    }
}
