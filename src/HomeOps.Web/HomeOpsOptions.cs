namespace HomeOps.Web;

public sealed class HomeOpsOptions
{
    public const string Section = "HomeOps";

    public string? BootstrapSecretFile { get; set; }
    public string? KioskSecretFile { get; set; }
    public string? DataProtectionKeysPath { get; set; }
    public string? CompromisedPasswordsFile { get; set; }
    public int AuthAttemptsPerMinute { get; set; } = 10;

    /// <summary>Réseaux CIDR des reverse proxies dont les en-têtes X-Forwarded-For et -Proto sont crus (spec §15.2).</summary>
    public string[] TrustedProxies { get; set; } = [];
}
