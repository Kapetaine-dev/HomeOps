namespace HomeOps.Worker.Docker;

/// <summary>
/// Connecteur Docker joint par le worker (spec §4.2, §14.4), fixé au déploiement : HomeOps:Connector (Url, ClientCertificate,
/// ClientKey, ServerCertificate en PEM). Sans Url, aucun conteneur n'est vérifié ni relevé. L'identifiant du connecteur est
/// l'autorité de son URL : un connecteur déplacé rend inconnues les liaisons existantes jusqu'à leur réassociation.
/// </summary>
public sealed record ConnectorSettings(Uri? Url, string? ClientCertificate, string? ClientKey, string? ServerCertificate)
{
    public const int MaxIdLength = 100;

    public string? Id => Url?.GetLeftPart(UriPartial.Authority);

    /// <summary>Lit et valide la configuration ; une valeur invalide arrête le démarrage avec la clé en cause.</summary>
    public static ConnectorSettings From(IConfiguration configuration)
    {
        string? Value(string key) => configuration[$"HomeOps:Connector:{key}"] is { } value && value.Trim().Length > 0 ? value.Trim() : null;
        if (Value("Url") is not { } url)
            return new ConnectorSettings(null, null, null, null);
        var uri = Uri.TryCreate(url, UriKind.Absolute, out var u) && u.Scheme == Uri.UriSchemeHttps && u.UserInfo.Length == 0
            && u.AbsolutePath == "/" && u.Query.Length == 0 && u.Fragment.Length == 0 && u.GetLeftPart(UriPartial.Authority).Length <= MaxIdLength
                ? u : throw Invalid("Url", $"une URL https:// à la racine, sans identifiants, chemin, requête ni fragment, de {MaxIdLength} caractères au plus");
        return new ConnectorSettings(uri, Pem("ClientCertificate"), Pem("ClientKey"), Pem("ServerCertificate"));

        string Pem(string key) => Value(key) is { } path && File.Exists(path) ? path : throw Invalid(key, "un fichier PEM existant, avec Connector:Url");
    }

    internal static FormatException Invalid(string key, string expected) => new($"HomeOps:Connector:{key} est invalide : attendu {expected}.");
}
