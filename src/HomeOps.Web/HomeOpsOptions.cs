namespace HomeOps.Web;

public sealed class HomeOpsOptions
{
    public const string Section = "HomeOps";

    public string? DatabasePasswordFile { get; set; }
    public string? BootstrapSecretFile { get; set; }
    public string? KioskSecretFile { get; set; }
    public string? DataProtectionKeysPath { get; set; }
    public string? CompromisedPasswordsFile { get; set; }
    public int AuthAttemptsPerMinute { get; set; } = 10;
}
