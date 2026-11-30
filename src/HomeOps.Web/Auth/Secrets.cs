using System.Security.Cryptography;
using System.Text;
using Microsoft.Extensions.Options;

namespace HomeOps.Web.Auth;

/// <summary>Secrets de déploiement lus dans des fichiers protégés, comparés en temps constant et jamais journalisés.</summary>
public sealed class Secrets(IOptions<HomeOpsOptions> options)
{
    /// <summary>32 octets aléatoires encodés : au moins 43 caractères en base64, 64 en hexadécimal.</summary>
    private const int MinimumLength = 43;

    public bool BootstrapConfigured => Read(options.Value.BootstrapSecretFile) is not null;

    public bool MatchesBootstrap(string? candidate) => Matches(options.Value.BootstrapSecretFile, candidate);

    public bool MatchesKiosk(string? candidate) => Matches(options.Value.KioskSecretFile, candidate);

    /// <summary>Change dès que le secret kiosque est remplacé : les sessions kiosque existantes deviennent invalides.</summary>
    public string? KioskVersion() =>
        Read(options.Value.KioskSecretFile) is { } secret ? Convert.ToHexString(Digest(secret))[..16] : null;

    private static bool Matches(string? path, string? candidate) =>
        Read(path) is { } secret && candidate is not null
        && CryptographicOperations.FixedTimeEquals(Digest(secret), Digest(candidate.Trim()));

    private static string? Read(string? path) =>
        path is not null && File.Exists(path) && File.ReadAllText(path).Trim() is { Length: >= MinimumLength } secret ? secret : null;

    private static byte[] Digest(string value) => SHA256.HashData(Encoding.UTF8.GetBytes(value));
}
