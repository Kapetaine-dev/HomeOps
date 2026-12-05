using System.Net;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using HomeOps.Data.Energy;
using HomeOps.Data.Monitoring;
using HomeOps.Worker.Probes;

namespace HomeOps.Worker.Energy;

/// <summary>Lecture de la prise : identité de l'appareil (null si elle n'a pas pu être lue) et mesure ou code d'échec.</summary>
public sealed record ShellyReading(string? Identity, EnergySample Sample);

/// <summary>
/// Client de l'API locale de la prise (spec §11.2) : deux GET seulement, Shelly.GetDeviceInfo puis PM1.GetStatus?id=0, sur le
/// port 80 d'une adresse validée par la politique réseau, en 5 s au plus. Un challenge reçoit l'authentification Digest
/// SHA-256 de Shelly (utilisateur admin) ; le mot de passe n'est jamais envoyé en Basic. Le Digest ne part que vers la prise
/// attendue : realm égal à son identité (Shelly prend l'identifiant de l'appareil), identité vérifiée avant PM1.GetStatus.
/// Aucune commande n'est envoyée à la prise (REQ-E10) : ni Switch.Set, ni ResetCounters.
/// </summary>
public sealed partial class ShellyClient(TargetResolver resolve, TimeProvider clock, ILogger<ShellyClient> logger)
{
    public const string User = "admin";
    private const int BodyLimit = 64 * 1024;
    private const int IdentityLength = 128; // varchar(128)

    /// <summary>Port de l'API locale ; changé seulement par les tests, pour le simulateur.</summary>
    internal int Port { get; init; } = 80;

    /// <summary>Lit la prise ; <paramref name="expected"/> est l'identité de la source relevée, null pour tester une prise.</summary>
    public async Task<ShellyReading> ReadAsync(string address, string? password, string? expected, CancellationToken stopping)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(stopping);
        timeout.CancelAfter(Sources.Timeout);
        string? identity = null;
        try
        {
            using var client = Client();
            // Prise attendue : un autre realm est une autre prise. Prise testée : son identité n'est pas encore connue.
            var info = await GetAsync(client, address, "/rpc/Shelly.GetDeviceInfo", "", password, expected, EnergyErrors.IdentityChanged, timeout.Token);
            identity = info["id"] is JsonValue id && id.TryGetValue<string>(out var value) && value.Length is > 0 and <= IdentityLength
                && value.All(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '_') ? value : throw new ShellyException(EnergyErrors.JsonInvalid);
            if (expected is not null && identity != expected)
                throw new ShellyException(EnergyErrors.IdentityChanged);
            var status = await GetAsync(client, address, "/rpc/PM1.GetStatus", "id=0", password, identity, EnergyErrors.AuthUnsupported, timeout.Token);
            var observed = clock.GetUtcNow();
            if (status["errors"] is JsonArray { Count: > 0 })
                return new(identity, new EnergySample(observed, null, null, EnergyErrors.DeviceError));
            return new(identity, new EnergySample(observed, Number(status["apower"]), Number((status["aenergy"] as JsonObject)?["total"])));
        }
        catch (ShellyException e)
        {
            return Failure(identity, e.Code);
        }
        catch (OperationCanceledException) when (!stopping.IsCancellationRequested)
        {
            return Failure(identity, ProbeErrors.Timeout);
        }
        catch (Exception e) when (TargetConnection.Classify(e) is { } code)
        {
            return Failure(identity, code);
        }
        catch (Exception e) when (!stopping.IsCancellationRequested)
        {
            logger.LogError(e, "Lecture de la prise impossible : erreur inattendue.");
            return Failure(identity, ProbeErrors.Internal);
        }
    }

    private ShellyReading Failure(string? identity, string code) => new(identity, new EnergySample(clock.GetUtcNow(), null, null, code));

    private HttpClient Client() => new(new SocketsHttpHandler
    {
        AllowAutoRedirect = false,
        UseCookies = false,
        UseProxy = false,
        AutomaticDecompression = DecompressionMethods.None,
        ConnectCallback = async (context, token) => new System.Net.Sockets.NetworkStream(
            await TargetConnection.ConnectAsync(resolve, new TargetAddress(context.DnsEndPoint.Host.Trim('[', ']'), context.DnsEndPoint.Port), token),
            ownsSocket: true),
    }) { Timeout = Timeout.InfiniteTimeSpan };

    /// <summary>
    /// GET d'une méthode RPC, avec une seule réponse au challenge Digest, si son realm est <paramref name="realm"/> (sinon
    /// <paramref name="mismatch"/>, sans rien envoyer) ; corps JSON objet de 64 Kio au plus.
    /// </summary>
    private async Task<JsonObject> GetAsync(HttpClient client, string address, string path, string query, string? password, string? realm,
        string mismatch, CancellationToken ct)
    {
        var uri = new UriBuilder(Uri.UriSchemeHttp, address, Port, path) { Query = query }.Uri;
        using var first = await SendAsync(client, uri, null, ct);
        if (first.StatusCode != HttpStatusCode.Unauthorized)
            return await BodyAsync(first, ct);
        var offers = first.Headers.WwwAuthenticate.Where(h => h.Scheme.Equals("Digest", StringComparison.OrdinalIgnoreCase)).ToList();
        if (offers.Count == 0)
            throw new ShellyException(EnergyErrors.AuthUnsupported); // Basic ou schéma inconnu : jamais de mot de passe en clair
        if (password is null)
            throw new ShellyException(EnergyErrors.AuthRequired);
        var challenge = offers.Select(o => Challenge.Parse(o.Parameter)).FirstOrDefault(c => c is not null)
            ?? throw new ShellyException(EnergyErrors.AuthUnsupported);
        if (realm is not null && challenge.Realm != realm)
            throw new ShellyException(mismatch);
        using var second = await SendAsync(client, uri, challenge.Answer(uri.PathAndQuery, password), ct);
        if (second.StatusCode == HttpStatusCode.Unauthorized)
            throw new ShellyException(EnergyErrors.AuthFailed);
        return await BodyAsync(second, ct);
    }

    private static async Task<HttpResponseMessage> SendAsync(HttpClient client, Uri uri, AuthenticationHeaderValue? authorization, CancellationToken ct)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, uri);
        request.Headers.UserAgent.ParseAdd("HomeOps");
        request.Headers.Authorization = authorization;
        return await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, ct);
    }

    private static async Task<JsonObject> BodyAsync(HttpResponseMessage response, CancellationToken ct)
    {
        if (!response.IsSuccessStatusCode)
            throw new ShellyException(ProbeErrors.HttpStatus);
        if (response.Content.Headers.ContentLength > BodyLimit)
            throw new ShellyException(EnergyErrors.BodyTooLarge);
        await using var stream = await response.Content.ReadAsStreamAsync(ct);
        var buffer = new byte[BodyLimit + 1];
        int read, length = 0;
        while (length < buffer.Length && (read = await stream.ReadAsync(buffer.AsMemory(length), ct)) > 0)
            length += read;
        if (length > BodyLimit)
            throw new ShellyException(EnergyErrors.BodyTooLarge);
        try
        {
            // Clé en double refusée à la lecture, plutôt qu'à l'accès au champ.
            return JsonNode.Parse(buffer.AsSpan(0, length), documentOptions: new() { AllowDuplicateProperties = false }) as JsonObject
                ?? throw new ShellyException(EnergyErrors.JsonInvalid);
        }
        catch (JsonException)
        {
            throw new ShellyException(EnergyErrors.JsonInvalid);
        }
    }

    /// <summary>Nombre JSON, null s'il est absent ou d'un autre type (relevé incomplet) ; sa validité relève du domaine.</summary>
    private static double? Number(JsonNode? node) =>
        node is JsonValue value && value.GetValueKind() == JsonValueKind.Number && value.TryGetValue<double>(out var number) ? number : null;

    /// <summary>Challenge Digest SHA-256, qop auth (RFC 7616) ; null pour tout autre algorithme ou un paramètre répété.</summary>
    private sealed partial record Challenge(string Realm, string Nonce, string? Opaque)
    {
        public static Challenge? Parse(string? parameter)
        {
            var fields = new Dictionary<string, string>();
            foreach (Match m in Field().Matches(parameter ?? ""))
                if (!fields.TryAdd(m.Groups[1].Value.ToLowerInvariant(), m.Groups[2].Success ? m.Groups[2].Value : m.Groups[3].Value))
                    return null;
            return fields.TryGetValue("realm", out var realm) && fields.TryGetValue("nonce", out var nonce)
                && fields.GetValueOrDefault("algorithm") is { } algorithm && algorithm.Equals("SHA-256", StringComparison.OrdinalIgnoreCase)
                && fields.GetValueOrDefault("qop") is { } qop && qop.Split(',').Any(q => q.Trim() == "auth")
                ? new(realm, nonce, fields.GetValueOrDefault("opaque")) : null;
        }

        public AuthenticationHeaderValue Answer(string uri, string password)
        {
            const string count = "00000001";
            var cnonce = Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(16));
            var ha1 = Hash($"{User}:{Realm}:{password}");
            var ha2 = Hash($"GET:{uri}");
            var response = Hash($"{ha1}:{Nonce}:{count}:{cnonce}:auth:{ha2}");
            var opaque = Opaque is null ? "" : $", opaque=\"{Opaque}\"";
            return new("Digest", $"username=\"{User}\", realm=\"{Realm}\", nonce=\"{Nonce}\", uri=\"{uri}\", algorithm=SHA-256, qop=auth, " +
                $"nc={count}, cnonce=\"{cnonce}\", response=\"{response}\"{opaque}");
        }

        private static string Hash(string value) => Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(value)));

        [GeneratedRegex("""([A-Za-z]+)=(?:"([^"]*)"|([^,\s"]+))""")]
        private static partial Regex Field();
    }

    private sealed class ShellyException(string code) : Exception(code)
    {
        public string Code { get; } = code;
    }
}
