using System.Globalization;
using HomeOps.Data;
using HomeOps.Data.Energy;
using HomeOps.Data.Monitoring;
using Microsoft.AspNetCore.Mvc.ModelBinding;
using Microsoft.EntityFrameworkCore;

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
public sealed record ServicesPage(string? Query, int Total, IReadOnlyList<Service> Services, IReadOnlyDictionary<Guid, ServiceStatus> Statuses,
    Service? Selected, Maintenance? Maintenance, IReadOnlyList<Probe> Probes, string Tab, DateTimeOffset Now, TimeZoneInfo Zone,
    IReadOnlyDictionary<Guid, ProbeResult> LastResults, string? Error = null, string? Notice = null)
{
    /// <summary>Liaison Docker active du service sélectionné, et saisie à réafficher après un refus.</summary>
    public DockerAssociation? Association { get; init; }

    /// <summary>Derniers contrôles réels des services listés et du service sélectionné, pour les barres de pouls.</summary>
    public IReadOnlyDictionary<Guid, IReadOnlyList<Beat>> Beats { get; init; } = new Dictionary<Guid, IReadOnlyList<Beat>>();
    public string? ContainerInput { get; init; }

    /// <summary>Dernière intervention de la liaison, conteneur bloqué par une intervention (REQ-D04, REQ-D10).</summary>
    public Intervention? LastIntervention { get; init; }
    public bool Blocked { get; init; }

    /// <summary>Mode de récupération posé par une restauration : commandes suspendues jusqu'à sa levée (REQ-OPS04).</summary>
    public DateTimeOffset? Recovery { get; init; }

    /// <summary>Commande à confirmer et sa clé d'idempotence, créée à l'affichage : un double envoi ne la rejoue pas (REQ-D08).</summary>
    public InterventionAction? Confirm { get; init; }
    public Guid ConfirmKey { get; init; }
}

/// <summary>
/// Vue d'ensemble (spec §12.1) : services et leur état, incidents actifs, collecte du worker, courriels, mode de
/// récupération et carte énergie (énergie du jour de la source des Réglages).
/// </summary>
public sealed record DashboardPage(IReadOnlyList<Service> Services, IReadOnlyDictionary<Guid, ServiceStatus> Statuses,
    IReadOnlyList<IncidentRow> ActiveIncidents, bool WorkerAlive, bool MailFailing, DateTimeOffset Now, TimeZoneInfo Zone,
    DateTimeOffset? Recovery, EnergySummary? Energy, EnergyTotal? EnergyToday)
{
    /// <summary>Services au plus disposés en orbite (design « Organique ») ; au-delà, en grille.</summary>
    public const int OrbitMax = 8;

    /// <summary>
    /// Services disposés en orbite sur grand écran : 8 au plus, chacun avec son seul badge de disponibilité ; un mode ou un
    /// avertissement de certificat ne tiendrait pas dans une bulle avec le motif et la fraîcheur, la grille les montre en entier.
    /// </summary>
    public bool Orbit => Services.Count is > 0 and <= OrbitMax
        && Services.All(s => s.Mode == ServiceMode.Normal && Statuses[s.Id].CertificateExpiresAt is null);

    /// <summary>Période de l'actualisation automatique : la synthèse entière est relue en un seul appel groupé (REQ-ECO02).</summary>
    public const int RefreshSeconds = 15;

    /// <summary>Derniers contrôles réels de chaque service, pour les barres de pouls.</summary>
    public IReadOnlyDictionary<Guid, IReadOnlyList<Beat>> Beats { get; init; } = new Dictionary<Guid, IReadOnlyList<Beat>>();

    public int Count(Availability availability) => Services.Count(s => Statuses[s.Id].Availability == availability);

    /// <summary>
    /// Transition utile annoncée au lecteur d'écran quand elle change (§16) : décompte et avertissements, jamais toute la synthèse.
    /// </summary>
    public string Announcement => string.Join(" ; ", new[]
    {
        $"{Plural(Count(Availability.Available), "disponible")}, {Plural(Count(Availability.Unavailable), "indisponible")}, " +
        $"{Plural(Count(Availability.Unknown), "inconnu")}",
        Ui.ActiveIncidents(ActiveIncidents.Count).ToLowerInvariant(),
        WorkerAlive ? null : "collecte interrompue",
        MailFailing ? "courriels en difficulté" : null,
        Recovery is null ? null : "instance en mode de récupération",
    }.OfType<string>());

    private static string Plural(int count, string word) => $"{count} {word}{(count > 1 ? "s" : "")}";

    /// <summary>Synthèse calculée côté serveur, pour la vue d'ensemble et, réduite, pour le kiosque (REQ-U06).</summary>
    public static async Task<DashboardPage> LoadAsync(HomeOpsDbContext db, DateTimeOffset now, CancellationToken ct, bool beats = true)
    {
        var services = await db.Services.AsNoTracking().OrderBy(s => s.NormalizedName).ToListAsync(ct);
        var incidents = await (
            from i in db.Incidents.AsNoTracking().Active()
            join p in db.Probes on i.ProbeId equals p.Id
            join s in db.Services on p.ServiceId equals s.Id
            orderby i.OpenedAt descending, i.Id descending
            select new IncidentRow(i, s.Id, s.Name, p.Name)).ToListAsync(ct);
        var energy = await db.SummaryAsync(null, now, ct);
        var today = energy is null ? null : (await db.DaysAsync(energy.Source.Id, 1, now, ct)).Total;
        Guid[] ids = [.. services.Select(s => s.Id)];
        return new DashboardPage(services, await db.StatusesAsync(ids, now, ct), incidents,
            await db.IsAliveAsync(now, ct), await db.IsFailingAsync(now, ct), now, await db.ZoneAsync(ct), await db.RecoverySinceAsync(ct),
            energy, today) { Beats = beats ? await db.PulsesAsync(ids, now, ct) : new Dictionary<Guid, IReadOnlyList<Beat>>() };
    }
}

/// <summary>Réglages de l'instance modifiables dans l'interface (spec §12.1, REG-01 à REG-03) ; le relais SMTP reste au déploiement.</summary>
public sealed class SettingsForm
{
    public string? NotificationEmail { get; set; }
    public string? Timezone { get; set; }
    public bool ReduceMotion { get; set; }
    public int? DefaultIntervalSeconds { get; set; }
    public int? DefaultTimeoutSeconds { get; set; }
    public int? DefaultFailThreshold { get; set; }
    public int? DefaultSuccessThreshold { get; set; }
    public int? TlsWarningDays { get; set; }
    public uint Version { get; set; }
}

public sealed record SettingsPage(SettingsForm Form, SmtpSettings Smtp, Notification? LastTest, bool MailFailing, TimeZoneInfo Zone,
    EnergyCard Energy, bool Conflict = false, string? Notice = null, string? Error = null);

/// <summary>
/// Réglages énergie (spec §12.4) : le mot de passe de la prise est en écriture seule, vide pour garder celui enregistré ;
/// le tarif accepte la virgule ; Revision détecte une configuration modifiée entre-temps.
/// </summary>
public sealed class EnergyForm
{
    public const int PasswordLength = 128, MaxPower = 10_000;

    public bool Enabled { get; set; }
    public string? Address { get; set; }
    public string? Password { get; set; }
    public bool RemovePassword { get; set; }
    public string? Tariff { get; set; }
    public int? MaxPowerW { get; set; }
    public long Revision { get; set; }

    public static EnergyForm From(EnergySource? source) => new()
    {
        Enabled = source?.Enabled ?? false, Address = source?.Address, Tariff = source?.TariffEurPerKwh?.ToString("0.####", Ui.French),
        MaxPowerW = source?.MaxPowerW is { } max ? (int)max : null, Revision = source.Revision(),
    };

    /// <summary>Tarif saisi : null si vide, false s'il n'est pas un nombre de 0 à 10 €/kWh avec 4 décimales au plus.</summary>
    public bool TryTariff(out decimal? tariff)
    {
        tariff = null;
        var value = Tariff?.Trim().Replace(',', '.');
        if (string.IsNullOrEmpty(value))
            return true;
        if (!decimal.TryParse(value, NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out var parsed) || !Data.Energy.Tariff.IsValid(parsed))
            return false;
        tariff = parsed;
        return true;
    }
}

/// <summary>Carte Énergie des Réglages : mode du déploiement, source configurée en dernier, dernier relevé et résultat d'un test.</summary>
public sealed record EnergyCard(EnergyForm Form, EnergySourceKind Mode, EnergySource? Source, EnergyReading? LastReading,
    string? Notice = null, string? Error = null, bool Conflict = false);

public sealed record IncidentRow(Incident Incident, Guid ServiceId, string ServiceName, string ProbeName);

/// <summary>Filtres de l'écran Incidents, conservés dans chaque lien (spec §12.2, §12.4).</summary>
public sealed record IncidentFilter(string Status = "all", Guid? Service = null, DateOnly? From = null, DateOnly? To = null, int Page = 1)
{
    /// <summary>État connu seulement : la valeur repart dans les liens et l'en-tête Location.</summary>
    public string Status { get; init; } = Status is "active" or "resolved" or "closed" ? Status : "all";

    /// <summary>Lien vers un incident avec les filtres et un indicateur de résultat (« notice=noted »).</summary>
    public string Link(Guid id, string flag)
    {
        var query = Query();
        return $"/incidents/{id}{query}{(query.Length == 0 ? "?" : "&")}{flag}";
    }

    public string Query(string? status = null, int? page = null)
    {
        List<string> parts = [];
        if ((status ?? Status) is var s and not "all")
            parts.Add($"status={s}");
        if (Service is { } service)
            parts.Add($"service={service}");
        if (From is { } from)
            parts.Add($"from={from.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)}");
        if (To is { } to)
            parts.Add($"to={to.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)}");
        if ((page ?? Page) is var p and > 1)
            parts.Add($"page={p}");
        return parts.Count == 0 ? "" : "?" + string.Join("&", parts);
    }
}

public sealed record IncidentsPage(IncidentFilter Filter, IReadOnlyList<IncidentRow> Rows, int Total, IReadOnlyDictionary<string, int> Counts,
    IReadOnlyList<(Guid Id, string Name)> Services, IncidentRow? Selected, IReadOnlyList<IncidentNote> Notes, TimeZoneInfo Zone,
    string? Error = null, string? Notice = null, string? NoteText = null);

public sealed record ServiceEditPage(Guid? Id, ServiceForm Form, bool Conflict = false);

public sealed record ProbeEditPage(Guid ServiceId, string ServiceName, Guid? Id, ProbeForm Form, bool ConfirmationRequired = false,
    bool Conflict = false);

public static class Validation
{
    public static readonly (int Min, int Max) Interval = (30, 3_600);
    public static readonly (int Min, int Max) TlsInterval = (3_600, 86_400);

    /// <summary>Intervalle, délai et seuils d'une sonde ou de leurs défauts (« Default… »), aux bornes du §7.2 et du MPD.</summary>
    public static void ProbeTiming(this ModelStateDictionary state, string prefix, int? interval, int? timeout, int? fail, int? success,
        (int Min, int Max) bounds)
    {
        if (interval is not { } i || i < bounds.Min || i > bounds.Max)
            state.AddModelError($"{prefix}IntervalSeconds", $"L'intervalle doit être compris entre {bounds.Min} et {bounds.Max} secondes.");
        if (timeout is not (>= 1 and <= 15) || timeout >= interval)
            state.AddModelError($"{prefix}TimeoutSeconds", "Le délai doit être compris entre 1 et 15 secondes, et inférieur à l'intervalle.");
        if (fail is not (>= 1 and <= 10))
            state.AddModelError($"{prefix}FailThreshold", "Le seuil d'échecs doit être compris entre 1 et 10.");
        if (success is not (>= 1 and <= 10))
            state.AddModelError($"{prefix}SuccessThreshold", "Le seuil de réussites doit être compris entre 1 et 10.");
    }

    /// <summary>Nom d'un service ou d'une sonde : 1 à 80 caractères, sans espaces de bord (spec §6.1).</summary>
    public static string Name(this ModelStateDictionary state, string? value)
    {
        var name = value?.Trim() ?? "";
        if (name.Length is < 1 or > 80)
            state.AddModelError("Name", "Le nom doit contenir de 1 à 80 caractères.");
        return name;
    }
}
