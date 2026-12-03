using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text.RegularExpressions;

namespace HomeOps.Connector;

/// <summary>
/// Configuration du connecteur, fournie au déploiement et validée au démarrage (spec §4.2) : liste des conteneurs
/// autorisés par identifiant complet, certificats clients épinglés, journal et socket Docker. Le Web ne peut rien élargir.
/// </summary>
public sealed partial class ConnectorOptions
{
    public required IReadOnlySet<string> Allowlist { get; init; }
    /// <summary>Empreintes SHA-256 des certificats clients admis : l'instance HomeOps autorisée (plusieurs pour une rotation).</summary>
    public required IReadOnlySet<string> Clients { get; init; }
    public required string Journal { get; init; }
    public required string DockerSocket { get; init; }
    /// <summary>Échéance d'une opération (inspections et commande), sous le délai de 30 s du worker (spec §10.2).</summary>
    public required TimeSpan ActionTimeout { get; init; }

    [GeneratedRegex(@"^[0-9a-f]{64}\z")]
    internal static partial Regex FullId();

    public bool Accepts(X509Certificate2 certificate) =>
        Clients.Contains(certificate.GetCertHashString(HashAlgorithmName.SHA256))
        && certificate.NotBefore <= DateTime.Now && DateTime.Now <= certificate.NotAfter;

    public static ConnectorOptions Load(IConfiguration config)
    {
        var allowlist = File.ReadLines(Required(config, "Connector:Allowlist"))
            .Select((line, index) => (Line: line.Trim(), Number: index + 1))
            .Where(l => l.Line.Length > 0 && !l.Line.StartsWith('#'))
            .Select(l => FullId().IsMatch(l.Line) ? l.Line
                : throw new InvalidOperationException($"Connector:Allowlist, ligne {l.Number} : identifiant complet attendu (64 caractères hexadécimaux)."))
            .ToHashSet();
        var clients = new X509Certificate2Collection();
        clients.ImportFromPemFile(Required(config, "Connector:ClientCertificates"));
        if (clients.Count == 0)
            throw new InvalidOperationException("Connector:ClientCertificates : aucun certificat client.");
        var timeout = config.GetValue("Connector:ActionTimeoutSeconds", 25);
        if (timeout is < 1 or > 25)
            throw new InvalidOperationException("Connector:ActionTimeoutSeconds : entre 1 et 25 secondes.");
        return new ConnectorOptions
        {
            Allowlist = allowlist,
            Clients = clients.Select(c => c.GetCertHashString(HashAlgorithmName.SHA256)).ToHashSet(),
            Journal = Required(config, "Connector:Journal"),
            DockerSocket = config["Connector:DockerSocket"] ?? "/var/run/docker.sock",
            ActionTimeout = TimeSpan.FromSeconds(timeout),
        };
    }

    static string Required(IConfiguration config, string key) =>
        config[key] is { Length: > 0 } value ? value : throw new InvalidOperationException($"{key} est requis.");
}
