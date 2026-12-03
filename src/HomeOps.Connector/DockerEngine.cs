using System.Net;
using System.Net.Http.Json;
using System.Net.Sockets;

namespace HomeOps.Connector;

/// <summary>
/// État lu d'un conteneur, et son délai d'arrêt propre (10 s par défaut chez Docker) : rien d'autre ne quitte
/// l'inspection (ni variables, ni secrets, REQ-D02).
/// </summary>
public sealed record ContainerInfo(string State, string? Health, bool Protected, int StopTimeout);

/// <summary>
/// Client minimal de Docker Engine par son socket Unix (spec §14.4) : inspect, start, stop et restart, sans bibliothèque
/// ni route générique. Version d'API figée ; un moteur qui ne la sert plus rend le connecteur indisponible.
/// </summary>
public sealed class DockerEngine(ConnectorOptions options) : IDisposable
{
    /// <summary>Docker Engine 25 et suivants (le moteur 29 n'accepte plus les versions antérieures).</summary>
    public const string ApiVersion = "1.44";
    /// <summary>Étiquette des conteneurs nécessaires à HomeOps, toujours refusés même s'ils sont dans la liste (spec §4.2).</summary>
    public const string ProtectedLabel = "homeops.component";
    static readonly TimeSpan ReadTimeout = TimeSpan.FromSeconds(5);

    // Une connexion par requête : aucune réémission implicite d'une commande sur une connexion réutilisée.
    readonly HttpClient http = new(new SocketsHttpHandler
    {
        ConnectCallback = async (_, ct) =>
        {
            var socket = new Socket(AddressFamily.Unix, SocketType.Stream, ProtocolType.Unspecified);
            try
            {
                await socket.ConnectAsync(new UnixDomainSocketEndPoint(options.DockerSocket), ct);
                return new NetworkStream(socket, ownsSocket: true);
            }
            catch
            {
                socket.Dispose();
                throw;
            }
        },
        PooledConnectionLifetime = TimeSpan.Zero,
        UseProxy = false,
        AllowAutoRedirect = false,
    })
    {
        BaseAddress = new Uri($"http://docker/v{ApiVersion}/"),
        Timeout = Timeout.InfiniteTimeSpan,
        MaxResponseContentBufferSize = 1 << 20,
    };

    /// <summary>Conteneur désigné par son identifiant complet exact ; null s'il n'existe pas.</summary>
    public async Task<ContainerInfo?> InspectAsync(string id, CancellationToken deadline)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(deadline);
        timeout.CancelAfter(ReadTimeout);
        using var response = await http.GetAsync($"containers/{id}/json", timeout.Token);
        if (response.StatusCode == HttpStatusCode.NotFound)
            return null;
        response.EnsureSuccessStatusCode();
        var container = await response.Content.ReadFromJsonAsync<Inspect>(timeout.Token);
        if (container?.Id != id || container.State?.Status is not { } state)
            throw new InvalidDataException("Réponse d'inspection inattendue.");
        return new ContainerInfo(state, container.State.Health?.Status,
            container.Config?.Labels?.ContainsKey(ProtectedLabel) == true, container.Config?.StopTimeout ?? 10);
    }

    /// <summary>
    /// Envoie start, stop ou restart et rend le statut HTTP de Docker ; l'arrêt suit le délai propre du conteneur.
    /// Échéance dépassée ou réponse coupée : exception, sans nouvel essai (le doute est tranché par l'appelant).
    /// </summary>
    public async Task<HttpStatusCode> RunAsync(string id, string action, CancellationToken deadline)
    {
        using var response = await http.PostAsync($"containers/{id}/{action}", null, deadline);
        return response.StatusCode;
    }

    /// <summary>Moteur joignable et servant la version d'API figée.</summary>
    public async Task<string?> VersionAsync()
    {
        using var timeout = new CancellationTokenSource(ReadTimeout);
        var version = await http.GetFromJsonAsync<EngineVersion>("/version", timeout.Token);
        return version is { ApiVersion: { } max, MinAPIVersion: { } min }
            && Version.Parse(min) <= Version.Parse(ApiVersion) && Version.Parse(ApiVersion) <= Version.Parse(max)
            ? version.Version : null;
    }

    /// <summary>Échec de connexion au socket : la commande n'a pas pu partir.</summary>
    public static bool NotSent(Exception e) => e is HttpRequestException { HttpRequestError: HttpRequestError.ConnectionError };

    public void Dispose() => http.Dispose();

    sealed record Inspect(string? Id, InspectState? State, InspectConfig? Config);
    sealed record InspectState(string? Status, InspectHealth? Health);
    sealed record InspectHealth(string? Status);
    sealed record InspectConfig(Dictionary<string, string>? Labels, int? StopTimeout);
    sealed record EngineVersion(string? Version, string? ApiVersion, string? MinAPIVersion);
}
