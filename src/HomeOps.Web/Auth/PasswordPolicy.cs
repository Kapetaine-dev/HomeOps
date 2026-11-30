using Microsoft.Extensions.Options;

namespace HomeOps.Web.Auth;

/// <summary>15 à 128 caractères, sans troncature ; mots de passe compromis refusés via une liste locale (spec §5.1).</summary>
public sealed class PasswordPolicy
{
    public const int MinLength = 15;
    public const int MaxLength = 128;

    private readonly HashSet<string> compromised = new(StringComparer.OrdinalIgnoreCase);

    public PasswordPolicy(IOptions<HomeOpsOptions> options, IHostEnvironment environment, ILogger<PasswordPolicy> logger)
    {
        using (var stream = typeof(PasswordPolicy).Assembly.GetManifestResourceStream("HomeOps.Web.Auth.compromised-passwords.txt")!)
        using (var reader = new StreamReader(stream))
            Load(reader.ReadToEnd());
        if (options.Value.CompromisedPasswordsFile is { } extra)
            Load(File.ReadAllText(extra));
        else if (environment.IsProduction())
            logger.LogWarning("HomeOps:CompromisedPasswordsFile non configuré : seule la liste de départ réduite est appliquée.");
    }

    public string? Validate(string? password, string login) => password switch
    {
        null or { Length: < MinLength } => $"Le mot de passe doit contenir au moins {MinLength} caractères.",
        { Length: > MaxLength } => $"Le mot de passe doit contenir au plus {MaxLength} caractères.",
        _ when string.Equals(password.Trim(), login.Trim(), StringComparison.OrdinalIgnoreCase) =>
            "Le mot de passe ne doit pas reprendre l'identifiant.",
        _ when compromised.Contains(password) => "Ce mot de passe figure dans la liste des mots de passe compromis.",
        _ => null,
    };

    private void Load(string content)
    {
        foreach (var line in content.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
            if (!line.StartsWith('#')) compromised.Add(line);
    }
}
