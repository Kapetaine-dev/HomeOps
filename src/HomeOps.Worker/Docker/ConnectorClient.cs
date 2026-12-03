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

    public string? Id { get; }

    public ConnectorClient(ConnectorSettings settings)
    {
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
        http = new HttpClient(handler) { BaseAddress = settings.Url, Timeout = Timeout, MaxResponseContentBufferSize = 64 * 1024 };
    }

    /// <summary>État d'un conteneur autorisé ; un état que HomeOps ne connaît pas est lu comme inconnu.</summary>
    public async Task<ContainerReading> ReadAsync(string containerId, CancellationToken stopping)
    {
        if (http is null)
            return new ContainerReading(ReadingOutcome.Failed, Code: Associations.NotConfigured);
        try
        {
            using var response = await http.GetAsync($"v1/containers/{containerId}/state", stopping);
            if (response.IsSuccessStatusCode)
            {
                var view = await response.Content.ReadFromJsonAsync<View>(stopping);
                return new ContainerReading(ReadingOutcome.Allowed,
                    view?.State is { } name && EnumNames<DockerState>.TryRead(name, out var state) ? state : DockerState.Unknown);
            }
            var code = await CodeAsync(response, stopping);
            return code is not null && Refusals.Contains(code)
                ? new ContainerReading(ReadingOutcome.Refused, Code: code)
                : new ContainerReading(ReadingOutcome.Failed, Code: code ?? "CONNECTOR_ERROR");
        }
        catch (TaskCanceledException) when (!stopping.IsCancellationRequested)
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

    /// <summary>Code du Problem Details, seulement s'il a la forme d'un code : jamais un texte libre du connecteur.</summary>
    private static async Task<string?> CodeAsync(HttpResponseMessage response, CancellationToken ct)
    {
        try
        {
            using var json = await JsonDocument.ParseAsync(await response.Content.ReadAsStreamAsync(ct), cancellationToken: ct);
            return json.RootElement.ValueKind == JsonValueKind.Object && json.RootElement.TryGetProperty("code", out var code)
                && code.ValueKind == JsonValueKind.String && CodeFormat().IsMatch(code.GetString()!) ? code.GetString() : null;
        }
        catch (JsonException)
        {
            return null;
        }
    }

    [GeneratedRegex(@"^[A-Z_]{1,64}\z")]
    private static partial Regex CodeFormat();

    private sealed record View(string? State);

    public void Dispose()
    {
        http?.Dispose();
        client?.Dispose();
    }
}
