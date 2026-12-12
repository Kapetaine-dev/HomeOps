using System.Collections.Concurrent;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using Microsoft.Extensions.Primitives;

namespace HomeOps.Pm1Simulator;

/// <summary>Comportement commandé par les scénarios de test (spec §17).</summary>
public enum Pm1Mode
{
    Normal,
    /// <summary>Réponse 500.</summary>
    Http500,
    /// <summary>apower et aenergy absents.</summary>
    MissingFields,
    /// <summary>Erreur signalée par le compteur (champ errors).</summary>
    CounterError,
    /// <summary>Connexion acceptée, aucune réponse.</summary>
    Silence,
    /// <summary>Challenge Basic seulement : HomeOps ne doit jamais envoyer son mot de passe en clair.</summary>
    BasicOnly,
    /// <summary>Corps de plus de 64 Kio, longueur annoncée.</summary>
    LargeBody,
    /// <summary>Corps de plus de 64 Kio envoyé par morceaux, sans longueur annoncée.</summary>
    ChunkedBody,
    /// <summary>aenergy est un nombre au lieu d'un objet.</summary>
    WrongTypes,
    /// <summary>Clé JSON en double.</summary>
    DuplicateKeys,
    /// <summary>Deux challenges : Digest MD5, puis Digest SHA-256.</summary>
    Md5First,
    /// <summary>Realm du challenge différent de l'identité de l'appareil.</summary>
    ForeignRealm,
}

/// <summary>Requête reçue par la prise simulée : méthode, chemin et schéma d'authentification présenté.</summary>
public sealed record Pm1Request(string Method, string Path, string? Authorization);

/// <summary>
/// Prise Shelly PM1 simulée : identité, mot de passe Digest (aucun si null), puissance et compteur. Le compteur avance à la
/// puissance courante ; une puissance nulle le fige, pour des relevés déterministes.
/// </summary>
public sealed class Pm1Device
{
    private readonly Lock gate = new();
    private DateTimeOffset since = DateTimeOffset.UtcNow;
    private double total = 12_000;

    public string Identity { get; set; } = "shellypmminig3-84fce63957f0";
    public string? Password { get; set; }
    public double Power { get; set; }
    public Pm1Mode Mode { get; set; }
    public ConcurrentQueue<Pm1Request> Requests { get; } = new();

    /// <summary>Nonces émis par les challenges : une réponse Digest à un autre nonce est refusée.</summary>
    internal ConcurrentDictionary<string, bool> Nonces { get; } = new();

    public double Total
    {
        get { lock (gate) return total + Power * (DateTimeOffset.UtcNow - since).TotalHours; }
        set { lock (gate) (total, since) = (value, DateTimeOffset.UtcNow); }
    }
}

public static class Pm1Simulator
{
    private const string User = "admin";

    /// <summary>Application de la prise ; les routes de pilotage /lab ne répondent que sur le port de contrôle.</summary>
    public static WebApplication Create(Pm1Device device, string url, string? controlUrl = null, int? control = null)
    {
        var builder = WebApplication.CreateSlimBuilder();
        builder.WebHost.UseUrls([url, .. controlUrl is null ? Array.Empty<string>() : [controlUrl]]);
        builder.Logging.ClearProviders();
        builder.Services.ConfigureHttpJsonOptions(o => o.SerializerOptions.Converters.Add(new JsonStringEnumConverter()));
        var app = builder.Build();
        app.Use(async (context, next) =>
        {
            var lab = context.Request.Path.StartsWithSegments("/lab");
            if (lab != (control is { } port && context.Connection.LocalPort == port))
            {
                context.Response.StatusCode = StatusCodes.Status404NotFound;
                return;
            }
            if (!lab && !context.Request.Path.StartsWithSegments("/delay"))
                device.Requests.Enqueue(new(context.Request.Method, context.Request.Path + context.Request.QueryString,
                    context.Request.Headers.Authorization.ToString().Split(' ')[0] is { Length: > 0 } scheme ? scheme : null));
            await next();
        });
        app.MapGet("/rpc/Shelly.GetDeviceInfo", Task<IResult> (HttpContext context) => Answer(context, device, () => new JsonObject
        {
            ["name"] = null, ["id"] = device.Identity, ["mac"] = device.Identity[^12..].ToUpperInvariant(), ["model"] = "S3PM-0010",
            ["gen"] = 3, ["fw_id"] = "20250101-000000/1.5.0", ["ver"] = "1.5.0", ["app"] = "MiniPMG3",
            ["auth_en"] = device.Password is not null, ["auth_domain"] = device.Password is null ? null : device.Identity,
        }));
        app.MapGet("/rpc/PM1.GetStatus", Task<IResult> (HttpContext context) => Answer(context, device, () => device.Mode switch
        {
            Pm1Mode.MissingFields => new JsonObject { ["id"] = 0, ["voltage"] = 230.4 },
            _ => new JsonObject
            {
                ["id"] = 0, ["voltage"] = 230.4, ["current"] = Math.Round(device.Power / 230.4, 3), ["apower"] = device.Power, ["freq"] = 50.0,
                ["aenergy"] = new JsonObject { ["total"] = Math.Round(device.Total, 3), ["by_minute"] = new JsonArray(0.0, 0.0, 0.0),
                    ["minute_ts"] = DateTimeOffset.UtcNow.ToUnixTimeSeconds() },
                ["errors"] = device.Mode == Pm1Mode.CounterError ? new JsonArray("overtemp") : null,
            },
        }));
        // Cible à latence contrôlée du jeu de charge (REC33, load-check.sh) : 200 après le délai demandé, hors du journal de la prise.
        app.MapGet("/delay/{ms:int:range(0,10000)}", async (int ms, CancellationToken ct) =>
        {
            await Task.Delay(ms, ct);
            return Results.Ok();
        });
        // Pilotage des scénarios (lab-check.sh) : état lu ou remplacé en JSON, requêtes reçues par la prise.
        app.MapGet("/lab/requests", () => device.Requests.ToArray());
        app.MapPut("/lab/state", (StateUpdate update) =>
        {
            device.Identity = update.Identity ?? device.Identity;
            device.Password = update.Password is "" ? null : update.Password ?? device.Password;
            if (update.Power is { } power)
                (device.Total, device.Power) = (device.Total, power); // compteur arrêté à sa valeur avant le changement de puissance
            if (update.Total is { } value)
                device.Total = value;
            device.Mode = update.Mode ?? device.Mode;
            return Results.NoContent();
        });
        return app;
    }

    private static async Task<IResult> Answer(HttpContext context, Pm1Device device, Func<JsonObject> body)
    {
        switch (device.Mode)
        {
            case Pm1Mode.Silence:
                await Task.Delay(Timeout.Infinite, context.RequestAborted);
                break;
            case Pm1Mode.Http500:
                return Results.StatusCode(StatusCodes.Status500InternalServerError);
            case Pm1Mode.BasicOnly when device.Password is not null:
                context.Response.Headers.WWWAuthenticate = $"Basic realm=\"{device.Identity}\"";
                return Results.Unauthorized();
        }
        var realm = device.Mode == Pm1Mode.ForeignRealm ? "shellypmminig3-intrus" : device.Identity;
        if (device.Password is { } password && !Digest.Accepts(context.Request, device, User, realm, password))
        {
            context.Response.Headers.WWWAuthenticate = device.Mode == Pm1Mode.Md5First
                ? new StringValues([Digest.Challenge(device, realm, "MD5"), Digest.Challenge(device, realm, "SHA-256")])
                : Digest.Challenge(device, realm, "SHA-256");
            return Results.Unauthorized();
        }
        var padding = new string('x', 70 * 1024);
        switch (device.Mode)
        {
            case Pm1Mode.LargeBody:
                var large = Encoding.UTF8.GetBytes(new JsonObject { ["id"] = 0, ["padding"] = padding }.ToJsonString());
                context.Response.ContentLength = large.Length;
                return Results.Bytes(large, "application/json");
            case Pm1Mode.ChunkedBody:
                context.Response.ContentType = "application/json";
                await context.Response.WriteAsync("{\"id\":0,\"padding\":\"");
                await context.Response.Body.FlushAsync(); // aucune longueur annoncée : envoi par morceaux
                await context.Response.WriteAsync(padding + "\"}");
                return Results.Empty;
        }
        var json = body();
        if (device.Mode == Pm1Mode.WrongTypes && json.ContainsKey("aenergy"))
            json["aenergy"] = 12_000;
        var text = json.ToJsonString();
        return Results.Text(device.Mode == Pm1Mode.DuplicateKeys ? "{\"id\":0," + text[1..] : text, "application/json");
    }

    private sealed record StateUpdate(string? Identity, string? Password, double? Power, double? Total, Pm1Mode? Mode);

    /// <summary>Authentification Digest SHA-256 des Shelly Gen2+ (qop auth, realm = identité de l'appareil, RFC 7616).</summary>
    private static class Digest
    {
        public static string Challenge(Pm1Device device, string realm, string algorithm)
        {
            var nonce = Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(8));
            device.Nonces[nonce] = true;
            return $"Digest qop=\"auth\", realm=\"{realm}\", nonce=\"{nonce}\", algorithm={algorithm}";
        }

        public static bool Accepts(HttpRequest request, Pm1Device device, string user, string realm, string password)
        {
            var header = request.Headers.Authorization.ToString();
            if (!header.StartsWith("Digest ", StringComparison.Ordinal))
                return false;
            var fields = header[7..].Split(',').Select(p => p.Split('=', 2)).Where(p => p.Length == 2)
                .ToDictionary(p => p[0].Trim(), p => p[1].Trim().Trim('"'));
            string Field(string name) => fields.GetValueOrDefault(name, "");
            var ha1 = Hash($"{user}:{realm}:{password}");
            var ha2 = Hash($"{request.Method}:{Field("uri")}");
            var expected = Hash($"{ha1}:{Field("nonce")}:{Field("nc")}:{Field("cnonce")}:{Field("qop")}:{ha2}");
            return Field("username") == user && Field("realm") == realm && Field("qop") == "auth" && Field("algorithm") == "SHA-256"
                && device.Nonces.ContainsKey(Field("nonce")) && Field("uri") == request.Path + request.QueryString
                && CryptographicOperations.FixedTimeEquals(Encoding.ASCII.GetBytes(expected), Encoding.ASCII.GetBytes(Field("response")));
        }

        private static string Hash(string value) => Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(value)));
    }
}
