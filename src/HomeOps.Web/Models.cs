using Microsoft.AspNetCore.Mvc.ModelBinding;

namespace HomeOps.Web;

public sealed class SetupForm
{
    public string? Secret { get; set; }
    public string? Login { get; set; }
    public string? Password { get; set; }
    public string? Confirmation { get; set; }
}

public sealed class LoginForm
{
    public string? Login { get; set; }
    public string? Password { get; set; }
    public string? ReturnUrl { get; set; }
}

public sealed class PasswordForm
{
    public string? CurrentPassword { get; set; }
    public string? NewPassword { get; set; }
    public string? Confirmation { get; set; }
}

public sealed class KioskForm
{
    public string? KioskSecret { get; set; }
}

public sealed record ProfilePage(string Login, string? PreviousLogin, string SessionStarted);

public sealed class ServiceForm
{
    public string? Name { get; set; }
    public string? Address { get; set; }
    public string? Description { get; set; }
    public string? Notes { get; set; }
    public uint Version { get; set; }
}

public sealed class ProbeForm
{
    public string? Name { get; set; }
    public string? Type { get; set; }
    public string? Target { get; set; }
    public int? Port { get; set; }
    public string? Sni { get; set; }
    public int? IntervalSeconds { get; set; }
    public int? TimeoutSeconds { get; set; }
    public int? ExpectedStatus { get; set; }
    public int? FailThreshold { get; set; }
    public int? SuccessThreshold { get; set; }
    public int Revision { get; set; }
    public bool ConfirmReplacement { get; set; }
}

/// <summary>Écran Services : liste, recherche et fiche sélectionnée (spec §12.1, §12.4).</summary>
public sealed record ServicesPage(string? Query, int Total, IReadOnlyList<HomeOps.Data.Service> Services,
    HomeOps.Data.Service? Selected, IReadOnlyList<HomeOps.Data.Probe> Probes, string Tab, DateTimeOffset Now,
    IReadOnlyDictionary<Guid, HomeOps.Data.ProbeResult> LastResults, string? Error = null, string? Notice = null);

public sealed record ServiceEditPage(Guid? Id, ServiceForm Form, bool Conflict = false);

public sealed record ProbeEditPage(Guid ServiceId, string ServiceName, Guid? Id, ProbeForm Form, bool ConfirmationRequired = false,
    bool Conflict = false);

public static class Validation
{
    /// <summary>Nom d'un service ou d'une sonde : 1 à 80 caractères, sans espaces de bord (spec §6.1).</summary>
    public static string Name(this ModelStateDictionary state, string? value)
    {
        var name = value?.Trim() ?? "";
        if (name.Length is < 1 or > 80)
            state.AddModelError("Name", "Le nom doit contenir de 1 à 80 caractères.");
        return name;
    }
}
