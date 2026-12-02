using System.Net.Mail;
using System.Text;
using Microsoft.Extensions.Configuration;

namespace HomeOps.Data.Monitoring;

public enum SmtpMode { StartTls, Tls, None }

/// <summary>
/// Relais SMTP et adresse publique (spec §9, §18.2), fixés au déploiement : HomeOps:Smtp (Host, Port, Mode, User,
/// PasswordFile, From), HomeOps:PublicBaseUrl, HomeOps:InstanceName et HomeOps:Environment (lab ou real). Le certificat du
/// relais est toujours vérifié ; un relais sans TLS n'est admis que dans le lab. Seul le destinataire se règle dans l'interface.
/// </summary>
public sealed record SmtpSettings(string? Host, int Port, SmtpMode Mode, string? User, string? PasswordFile, string? Sender,
    Uri? PublicBaseUrl, string InstanceName)
{
    public bool Configured => Host is not null;

    /// <summary>Domaine de l'expéditeur : salutation EHLO et Message-ID.</summary>
    public string Domain => Sender is { } sender ? sender[(sender.LastIndexOf('@') + 1)..] : "localhost";

    /// <summary>Secret lisible au démarrage du worker, seul à s'en servir (le Web n'affiche que la configuration publique).</summary>
    public void EnsureSecretReadable()
    {
        if (Configured && PasswordFile is { } file && !File.Exists(file))
            throw new FileNotFoundException($"HomeOps:Smtp:PasswordFile : fichier introuvable ({file}).");
    }

    /// <summary>Lit et valide la configuration ; une valeur invalide arrête le démarrage avec la clé en cause.</summary>
    public static SmtpSettings From(IConfiguration configuration)
    {
        string? Value(string key) => configuration[$"HomeOps:{key}"] is { } value && value.Trim().Length > 0 ? value.Trim() : null;
        var lab = Value("Environment") is "lab";
        var host = Value("Smtp:Host");
        var mode = Value("Smtp:Mode") is { } m
            ? Enum.TryParse<SmtpMode>(m, ignoreCase: true, out var parsed) && Enum.IsDefined(parsed) ? parsed : throw Invalid("Smtp:Mode", "StartTls, Tls ou None")
            : SmtpMode.StartTls;
        var port = Value("Smtp:Port") is { } p
            ? int.TryParse(p, out var number) && number is >= 1 and <= 65535 ? number : throw Invalid("Smtp:Port", "un port de 1 à 65535")
            : mode switch { SmtpMode.Tls => 465, SmtpMode.None => 25, _ => 587 };
        var from = Value("Smtp:From");
        var baseUrl = Value("PublicBaseUrl") is { } url
            ? Uri.TryCreate(url, UriKind.Absolute, out var uri) && (uri.Scheme == Uri.UriSchemeHttps || (lab && uri.Scheme == Uri.UriSchemeHttp))
              && uri.UserInfo.Length == 0 && uri.AbsolutePath == "/" && uri.Query.Length == 0 && uri.Fragment.Length == 0
                ? uri : throw Invalid("PublicBaseUrl", "une URL https:// à la racine, sans identifiants, chemin, requête ni fragment")
            : null;
        if (host is not null)
        {
            if (from is null || !IsAddress(from))
                throw Invalid("Smtp:From", "l'adresse d'expédition, sans nom affiché");
            if (mode == SmtpMode.None && !lab)
                throw Invalid("Smtp:Mode", "StartTls ou Tls : un relais sans TLS n'est admis que dans le lab (HomeOps:Environment=lab)");
            if (baseUrl is null)
                throw Invalid("PublicBaseUrl", "l'adresse publique de HomeOps, pour le lien des courriels");
            if (Value("Smtp:User") is not null && Value("Smtp:PasswordFile") is null)
                throw Invalid("Smtp:PasswordFile", "le fichier du secret, avec Smtp:User");
        }
        return new SmtpSettings(host, port, mode, Value("Smtp:User"), Value("Smtp:PasswordFile"), from, baseUrl, Value("InstanceName") ?? "HomeOps");
    }

    /// <summary>Adresse ASCII seule (pas de SMTPUTF8), sans nom affiché ni retour à la ligne (ck_instance_settings_email, en-têtes sûrs).</summary>
    public static bool IsAddress(string value) =>
        value.Length <= 254 && Ascii.IsValid(value) && !value.AsSpan().ContainsAny('\r', '\n') && MailAddress.TryCreate(value, out var address) && address.Address == value
        && address.DisplayName.Length == 0;

    private static FormatException Invalid(string key, string expected) => new($"HomeOps:{key} est invalide : attendu {expected}.");
}
