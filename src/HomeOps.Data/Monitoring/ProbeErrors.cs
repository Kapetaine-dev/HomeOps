namespace HomeOps.Data.Monitoring;

/// <summary>
/// Codes d'erreur nettoyés d'un résultat de sonde (REQ-P05) : stables, sans détail de l'exception ni donnée de la cible.
/// Délai dépassé, DNS et refus de connexion sont distingués ; Internal signale une panne de HomeOps (REQ-P09).
/// </summary>
public static class ProbeErrors
{
    public const string Timeout = "TIMEOUT";
    public const string DnsNotFound = "DNS_NOT_FOUND";
    public const string DnsFailure = "DNS_FAILURE";
    public const string HostNotAllowed = "HOST_NOT_ALLOWED";
    public const string AddressNotAllowed = "ADDRESS_NOT_ALLOWED";
    public const string PortNotAllowed = "PORT_NOT_ALLOWED";
    public const string ConnectionRefused = "CONNECTION_REFUSED";
    public const string HostUnreachable = "HOST_UNREACHABLE";
    public const string ConnectionReset = "CONNECTION_RESET";
    public const string ConnectionFailed = "CONNECTION_FAILED";
    public const string TlsHandshake = "TLS_HANDSHAKE";
    public const string TlsExpired = "TLS_CERT_EXPIRED";
    public const string TlsUntrusted = "TLS_CERT_UNTRUSTED";
    public const string TlsNameMismatch = "TLS_NAME_MISMATCH";
    public const string HttpStatus = "HTTP_STATUS";
    public const string HttpProtocol = "HTTP_PROTOCOL";
    public const string Internal = "INTERNAL";

    /// <summary>Refus de la politique réseau : HomeOps n'a pas pu conclure, la cible n'est pas en cause.</summary>
    public static bool IsPolicyRefusal(string? code) => code is HostNotAllowed or AddressNotAllowed or PortNotAllowed;

    /// <summary>Libellé affiché d'un code ; le statut HTTP reçu complète HTTP_STATUS.</summary>
    public static string Label(string? code, short? httpStatus = null) => code switch
    {
        Timeout => "délai dépassé",
        DnsNotFound => "nom introuvable",
        DnsFailure => "résolution DNS impossible",
        HostNotAllowed or AddressNotAllowed or PortNotAllowed => "refusé par la politique réseau",
        ConnectionRefused => "connexion refusée",
        HostUnreachable => "hôte injoignable",
        ConnectionReset => "connexion interrompue",
        ConnectionFailed => "connexion impossible",
        TlsHandshake => "négociation TLS impossible",
        TlsExpired => "certificat expiré",
        TlsUntrusted => "certificat non approuvé",
        TlsNameMismatch => "nom du certificat incorrect",
        HttpStatus => $"statut HTTP {httpStatus} inattendu",
        HttpProtocol => "réponse HTTP invalide",
        Internal => "erreur interne de HomeOps",
        _ => "erreur",
    };
}
