using System.Net;
using System.Net.Sockets;
using Microsoft.Extensions.Configuration;

namespace HomeOps.Data.Monitoring;

/// <summary>Hôte et port à joindre, extraits d'une cible de sonde.</summary>
public sealed record TargetAddress(string Host, int Port);

/// <summary>Refus explicite : code stable (journal, résultat de sonde) et message pour l'interface.</summary>
public sealed record TargetError(string Code, string Message);

public static class ProbeTargets
{
    /// <summary>Cible HTTP : URL http(s) sans identifiants ni fragment ; TCP/TLS : hôte ou IP et port (spec §6.1).</summary>
    public static (TargetAddress? Address, TargetError? Error) Parse(ProbeType type, string? target, int? port)
    {
        target = target?.Trim();
        if (string.IsNullOrEmpty(target) || target.Length > 2048)
            return Fail("TARGET_INVALID", "La cible est obligatoire (2048 caractères au plus).");
        if (type == ProbeType.Http)
        {
            if (!Uri.TryCreate(target, UriKind.Absolute, out var uri) || (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps))
                return Fail("TARGET_INVALID", "L'URL doit commencer par http:// ou https://.");
            if (uri.UserInfo.Length > 0)
                return Fail("TARGET_CREDENTIALS", "L'URL ne doit pas contenir d'identifiants.");
            if (target.Contains('#'))
                return Fail("TARGET_INVALID", "L'URL ne doit pas contenir de fragment (#).");
            return (new TargetAddress(uri.DnsSafeHost, uri.Port), null);
        }
        if (Uri.CheckHostName(target) is not (UriHostNameType.Dns or UriHostNameType.IPv4 or UriHostNameType.IPv6))
            return Fail("TARGET_INVALID", "Indiquez un nom d'hôte ou une adresse IP, sans schéma ni port.");
        if (port is not (>= 1 and <= 65535))
            return Fail("PORT_INVALID", "Le port doit être compris entre 1 et 65535.");
        return (new TargetAddress(target.Trim('[', ']'), port.Value), null);
    }

    /// <summary>Cible affichée : l'URL, ou « hôte:port » avec crochets autour d'une IPv6 (« [fd00::1]:443 »).</summary>
    public static string Display(string target, int? port) =>
        port is null ? target : target.Contains(':') ? $"[{target}]:{port}" : $"{target}:{port}";

    private static (TargetAddress?, TargetError?) Fail(string code, string message) => (null, new TargetError(code, message));
}

/// <summary>
/// Politique réseau des cibles (DEC12, spec §15.1), fixée au déploiement dans HomeOps:Targets : réseaux (CIDR), domaines
/// et ports autorisés, réseaux refusés (Denied : ceux des composants HomeOps). Rien n'est autorisé par défaut ; loopback,
/// link-local, multicast et métadonnées cloud restent toujours refusés. Toutes les adresses d'un nom doivent être
/// autorisées ; le worker se connecte à l'une d'elles, jamais à une adresse non contrôlée (REQ-SEC04).
/// </summary>
public sealed class TargetPolicy(IEnumerable<IPNetwork> networks, IEnumerable<string> domains, IEnumerable<(int From, int To)> ports,
    IEnumerable<IPNetwork>? denied = null)
{
    private static readonly IPNetwork[] Reserved = [.. new[]
    {
        "0.0.0.0/8", "127.0.0.0/8", "169.254.0.0/16", "100.100.100.200/32", "224.0.0.0/4", "240.0.0.0/4",
        "::/128", "::1/128", "fe80::/10", "ff00::/8", "fd00:ec2::254/128",
    }.Select(IPNetwork.Parse)];

    private readonly IPNetwork[] networks = [.. networks];
    private readonly string[] domains = [.. domains.Select(d => d.Trim('.').ToLowerInvariant())];
    private readonly (int From, int To)[] ports = [.. ports];
    private readonly IPNetwork[] denied = [.. denied ?? []];

    /// <summary>Lit HomeOps:Targets ; une valeur invalide arrête le démarrage avec la clé en cause.</summary>
    public static TargetPolicy From(IConfiguration configuration)
    {
        T[] List<T>(string key, Func<string, T> parse) => [.. configuration.GetSection($"HomeOps:Targets:{key}").GetChildren()
            .Select(c => c.Value?.Trim()).OfType<string>().Where(v => v.Length > 0).Select(v =>
            {
                try { return parse(v); }
                catch (FormatException e) { throw new FormatException($"HomeOps:Targets:{key} : « {v} » est invalide. {e.Message}", e); }
            })];
        return new TargetPolicy(List("Networks", IPNetwork.Parse), List("Domains", ParseDomain), List("Ports", ParsePorts),
            List("Denied", IPNetwork.Parse));
    }

    /// <summary>Vérifie la cible et renvoie les adresses autorisées à joindre, ou le motif du refus.</summary>
    public async Task<(IPAddress[] Addresses, TargetError? Error)> CheckAsync(TargetAddress target, CancellationToken ct)
    {
        if (!ports.Any(p => target.Port >= p.From && target.Port <= p.To))
            return Fail(ProbeErrors.PortNotAllowed, $"Le port {target.Port} n'est pas autorisé par la politique réseau.");
        IPAddress[] addresses;
        if (IPAddress.TryParse(target.Host, out var literal))
            addresses = [literal];
        else
        {
            var host = target.Host.TrimEnd('.').ToLowerInvariant();
            if (!domains.Any(d => host == d || host.EndsWith('.' + d)))
                return Fail(ProbeErrors.HostNotAllowed, $"Le nom {target.Host} n'appartient à aucun domaine autorisé.");
            try
            {
                addresses = await Dns.GetHostAddressesAsync(host, ct);
            }
            catch (SocketException e)
            {
                return e.SocketErrorCode == SocketError.HostNotFound
                    ? Fail(ProbeErrors.DnsNotFound, $"Le nom {target.Host} est introuvable.")
                    : Fail(ProbeErrors.DnsFailure, $"Résolution de {target.Host} impossible pour le moment.");
            }
            if (addresses.Length == 0)
                return Fail(ProbeErrors.DnsNotFound, $"Le nom {target.Host} est introuvable.");
        }
        var refused = addresses.FirstOrDefault(a => !IsAllowed(a));
        return refused is null
            ? (addresses, null)
            : Fail(ProbeErrors.AddressNotAllowed, $"L'adresse {refused} n'est pas autorisée par la politique réseau.");
    }

    public bool IsAllowed(IPAddress address)
    {
        if (address.IsIPv4MappedToIPv6)
            address = address.MapToIPv4();
        return !Reserved.Any(r => r.Contains(address)) && !denied.Any(d => d.Contains(address)) && networks.Any(n => n.Contains(address));
    }

    private static string ParseDomain(string value) => Uri.CheckHostName(value.Trim('.')) == UriHostNameType.Dns
        ? value
        : throw new FormatException("Nom de domaine attendu (« lan », « home.arpa »).");

    private static (int, int) ParsePorts(string value)
    {
        var bounds = value.Split('-', 2, StringSplitOptions.TrimEntries);
        return int.TryParse(bounds[0], out var from) && int.TryParse(bounds[^1], out var to) && from >= 1 && from <= to && to <= 65535
            ? (from, to)
            : throw new FormatException("Port ou plage de 1 à 65535 attendu (« 443 », « 8000-8100 »).");
    }

    private static (IPAddress[], TargetError?) Fail(string code, string message) => ([], new TargetError(code, message));
}
