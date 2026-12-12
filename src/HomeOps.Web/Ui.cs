using System.Globalization;
using System.Text;
using HomeOps.Data;
using HomeOps.Data.Docker;
using HomeOps.Data.Energy;
using HomeOps.Data.Monitoring;
using Microsoft.AspNetCore.Html;
using Microsoft.EntityFrameworkCore;

namespace HomeOps.Web;

/// <summary>Briques des vues, d'après le design « HomeOps Organique » : icônes (tracés 24 × 24) et thèmes.</summary>
public static class Ui
{
    public const string House = "M4 11 12 4l8 7v9h-5v-6H9v6H4z";
    public const string User = "M12 12a4 4 0 1 0 0-8 4 4 0 0 0 0 8zM4 21a8 8 0 0 1 16 0";
    public const string Check = "M6 12l4 4 8-9";
    public const string Pulse = "M3 12h4l3-7 4 14 3-7h4";
    public const string Logout = "M15 4h4v16h-4M10 8l-4 4 4 4M6 12h10";
    public const string Eye = "M2 12s3.6-7 10-7 10 7 10 7-3.6 7-10 7S2 12 2 12zM12 9a3 3 0 1 0 0 6 3 3 0 0 0 0-6z";
    public const string EyeOff = "M3 3l18 18M10.6 5.1A9.8 9.8 0 0 1 12 5c6.4 0 10 7 10 7a17 17 0 0 1-3.2 4.1M6.6 6.6A17.4 17.4 0 0 0 2 12s3.6 7 10 7a9.7 9.7 0 0 0 5.4-1.6M9.9 9.9a3 3 0 0 0 4.2 4.2";

    public static readonly (Theme Theme, string Label, string Icon)[] Themes =
    [
        (Theme.Light, "Clair", "M12 8a4 4 0 1 0 0 8 4 4 0 0 0 0-8zM12 2v2M12 20v2M4.9 4.9l1.4 1.4M17.7 17.7l1.4 1.4M2 12h2M20 12h2M4.9 19.1l1.4-1.4M17.7 6.3l1.4-1.4"),
        (Theme.Dark, "Sombre", "M20 14.5A8 8 0 0 1 9.5 4a8 8 0 1 0 10.5 10.5z"),
        (Theme.Red, "Rouge", "M12 3c.8 3.6 5 5.4 5 10a5 5 0 0 1-10 0c0-2.6 1.6-3.8 2-6 1 .8 1.8 1.9 2 3 1.2-2 1.3-4.6 1-7z"),
    ];

    public const string List = "M9 6h11M9 12h11M9 18h11M4 6h.01M4 12h.01M4 18h.01";
    public const string Plus = "M12 5v14M5 12h14";
    public const string Edit = "M4 20h4L18.5 9.5a2.1 2.1 0 0 0-3-3L5 17v3zM13.5 6.5l3 3";
    public const string Back = "M15 18l-6-6 6-6";
    public const string Alert = "M12 4l9 16H3zM12 10v4M12 17h.01";
    public const string Sliders = "M4 7h9M17 7h3M15 5v4M4 17h3M11 17h9M9 15v4";
    public const string Bolt = "M13 3 5 13h6l-1 8 8-10h-6z";
    public const string Pause = "M9 5v14M15 5v14";
    public const string Play = "M7 5l12 7-12 7z";

    /// <summary>Vignette d'un service (spec §12.5) : initiales et teinte locale déterministe, sans image externe.</summary>
    public static (string Initials, int Tint) Tile(string name)
    {
        var words = name.Split(' ', '-', '_', '.').Where(w => w.Length > 0).ToArray();
        var initials = words.Length > 1 ? $"{words[0][0]}{words[1][0]}" : name[..Math.Min(2, name.Length)];
        var hash = name.ToUpperInvariant().Aggregate(17, (h, c) => unchecked(h * 31 + c));
        return (initials.ToUpperInvariant(), (int)((uint)hash % 8));
    }

    public static readonly CultureInfo French = CultureInfo.GetCultureInfo("fr-FR");

    /// <summary>Puissance en W, une décimale au plus.</summary>
    public static string Watts(decimal value) => value.ToString("0.#", French);

    /// <summary>Énergie en kWh, trois décimales si nécessaire (spec §11.3).</summary>
    public static string Kwh(decimal value) => value.ToString("0.###", French);

    /// <summary>Coût estimatif arrondi à deux décimales, à l'affichage seulement (REQ-E08).</summary>
    public static string Euros(decimal cost) => Tariff.Display(cost).ToString("0.00", French);

    /// <summary>Tarif en €/kWh, quatre décimales au plus.</summary>
    public static string Rate(decimal eurPerKwh) => eurPerKwh.ToString("0.####", French);

    /// <summary>Jour abrégé : « mer. 02/12 ».</summary>
    public static string Day(DateOnly day) => day.ToString("ddd dd/MM", French);

    public static string Capitalize(string text) => text.Length == 0 ? text : char.ToUpper(text[0], French) + text[1..];

    /// <summary>Période lisible : « 30 s », « 5 min », « 24 h ».</summary>
    public static string Every(int seconds) => seconds switch
    {
        >= 3600 when seconds % 3600 == 0 => $"{seconds / 3600} h",
        >= 120 when seconds % 60 == 0 => $"{seconds / 60} min",
        _ => $"{seconds} s",
    };

    /// <summary>Date et heure dans le fuseau de l'instance : « 01/12/2026 08:35 ».</summary>
    public static string Local(this DateTimeOffset value, TimeZoneInfo zone, string format = "dd/MM/yyyy HH:mm") =>
        TimeZoneInfo.ConvertTime(value, zone).ToString(format, French);

    /// <summary>Instant UTC de l'attribut datetime de &lt;time&gt; : « 2026-12-03T11:00:15Z ».</summary>
    public static string Iso(DateTimeOffset value) => value.UtcDateTime.ToString("yyyy-MM-dd'T'HH:mm:ss'Z'", CultureInfo.InvariantCulture);

    /// <summary>Âge lisible d'une observation : « à l'instant », « il y a 42 s », « il y a 5 min ».</summary>
    public static string Ago(DateTimeOffset at, DateTimeOffset now) => (now - at) switch
    {
        var age when age < TimeSpan.FromSeconds(5) => "à l'instant",
        var age when age < TimeSpan.FromMinutes(1) => $"il y a {(int)age.TotalSeconds} s",
        var age when age < TimeSpan.FromHours(1) => $"il y a {(int)age.TotalMinutes} min",
        var age when age < TimeSpan.FromDays(1) => $"il y a {(int)age.TotalHours} h",
        var age => $"il y a {(int)age.TotalDays} j",
    };

    public static string AvailabilityCss(Availability availability) => availability switch
    {
        Availability.Available => "badge-up", Availability.Unavailable => "badge-down", _ => "badge-unknown",
    };

    public static string AvailabilityLabel(Availability availability) => availability switch
    {
        Availability.Available => "Disponible", Availability.Unavailable => "Indisponible", _ => "Inconnu",
    };

    /// <summary>État d'un incident ; RESOLVED et CLOSED sont deux fins distinctes (spec §8.1).</summary>
    public static (string Label, string Css) IncidentState(IncidentStatus status) => status switch
    {
        IncidentStatus.Open => ("Actif", "badge-down"),
        IncidentStatus.Acknowledged => ("Pris en charge", "badge-warn"),
        IncidentStatus.Resolved => ("Rétabli", "badge-up"),
        _ => ("Configuration remplacée", "badge-paused"),
    };

    public static string ActiveIncidents(int count) => count switch
    {
        0 => "Aucun incident actif", 1 => "1 incident actif", _ => $"{count} incidents actifs",
    };

    /// <summary>Motif d'échec d'un courriel, d'après son code nettoyé.</summary>
    public static string MailError(string? code) => code switch
    {
        "SMTP_NOT_CONFIGURED" => "aucun relais SMTP configuré au déploiement",
        "EXPIRED" => "abandonné après 15 minutes sans envoi",
        "SMTP_CONNECTION" => "relais SMTP injoignable",
        "SMTP_TLS" => "négociation TLS avec le relais impossible",
        "SMTP_TIMEOUT" => "délai dépassé avec le relais",
        Outbox.Uncertain => "connexion coupée après l'envoi : le relais a pu accepter le message",
        "SMTP_SECRET" => "secret SMTP illisible",
        { } smtp when smtp.StartsWith("SMTP_") => $"refus du relais (code {smtp[5..]})",
        _ => "erreur",
    };

    /// <summary>Motif d'un relevé ou d'un test de prise refusé, d'après son code nettoyé.</summary>
    public static string EnergyError(string? code) => code switch
    {
        EnergyErrors.AuthRequired => "la prise demande un mot de passe",
        EnergyErrors.AuthFailed => "mot de passe refusé par la prise",
        EnergyErrors.AuthUnsupported => "authentification non prise en charge : le mot de passe n'est jamais envoyé en clair",
        EnergyErrors.BodyTooLarge => "réponse de plus de 64 Kio",
        EnergyErrors.JsonInvalid => "réponse illisible",
        EnergyErrors.DeviceError => "erreur signalée par le compteur",
        EnergyErrors.IdentityChanged => "une autre prise répond à cette adresse",
        EnergyErrors.CredentialUnreadable => "mot de passe enregistré illisible : saisissez-le à nouveau",
        Readings.Incomplete => "mesure incomplète",
        Readings.OutOfRange => "mesure négative, non finie ou hors limites",
        ProbeErrors.HttpStatus => "statut HTTP inattendu",
        _ => ProbeErrors.Label(code),
    };

    /// <summary>État Docker relevé ; sans relevé ou sans réponse du connecteur, il reste inconnu.</summary>
    public static (string Label, string Css) Docker(DockerState? state) => state switch
    {
        DockerState.Running => ("En marche", "badge-up"),
        DockerState.Exited => ("Arrêté", "badge-down"),
        DockerState.Dead => ("Hors d'usage", "badge-down"),
        DockerState.Paused => ("En pause", "badge-paused"),
        DockerState.Created => ("Créé, jamais démarré", "badge-paused"),
        DockerState.Restarting => ("Redémarrage", "badge-busy"),
        DockerState.Removing => ("Suppression en cours", "badge-busy"),
        _ => ("Inconnu", "badge-unknown"),
    };

    /// <summary>Refus du connecteur pour un conteneur, d'après son code (REQ-API03).</summary>
    public static string DockerRefusal(string code) => code switch
    {
        "CONTAINER_NOT_ALLOWED" => "Ce conteneur n'est pas dans la liste des conteneurs autorisés du connecteur.",
        "CONTAINER_PROTECTED" => "Ce conteneur fait partie de HomeOps : il ne peut être ni associé ni piloté.",
        "CONTAINER_NOT_FOUND" => "Aucun conteneur ne porte cet identifiant sur l'hôte du connecteur.",
        _ => "Le connecteur refuse ce conteneur.",
    };

    public static string Verb(InterventionAction action) => action switch
    {
        InterventionAction.Start => "Démarrer", InterventionAction.Stop => "Arrêter", _ => "Redémarrer",
    };

    public static string Noun(InterventionAction action) => action switch
    {
        InterventionAction.Start => "Démarrage", InterventionAction.Stop => "Arrêt", _ => "Redémarrage",
    };

    /// <summary>
    /// Suivi d'une intervention (spec §10.4) : la réussite de Docker ne vaut pas rétablissement (REQ-D11) ; sans réponse,
    /// l'issue est relue dans le journal du connecteur, puis reste indéterminée tant qu'elle n'est pas vérifiée (REQ-D10).
    /// </summary>
    public static (string Label, string Css, string Detail) Intervention(Intervention intervention, DateTimeOffset now) => intervention switch
    {
        { State: InterventionState.Queued } => ("En file", "badge-busy", "En attente du worker, qui l'envoie au connecteur."),
        { State: InterventionState.Running, DispatchedAt: { } sent } when now - sent > Interventions.CommandTimeout =>
            ("Sans réponse", "badge-busy", "Pas de réponse dans le délai : son issue est relue dans le journal du connecteur, sans nouvel envoi."),
        { State: InterventionState.Running } => ("En cours", "badge-busy", "Envoyée au connecteur."),
        { State: InterventionState.Succeeded } => ("Réussie", "badge-up",
            "Docker a exécuté la commande ; seules les sondes déclarent le service rétabli."),
        { State: InterventionState.Failed } => ("Échouée", "badge-down", InterventionCode(intervention.ResultCode)),
        { LockReleasedAt: not null } => ("Indéterminée", "badge-unknown",
            $"Résultat indéterminé ; verrou levé par l'exploitant ({intervention.VerifiedBy}) : {intervention.LockReleaseReason}"),
        _ => ("Indéterminée", "badge-unknown", $"Résultat indéterminé, vérifier avant nouvelle action. {InterventionCode(intervention.ResultCode)}"),
    };

    /// <summary>Motif d'un échec ou d'un doute, d'après le code nettoyé du worker ou du connecteur.</summary>
    public static string InterventionCode(string? code) => code switch
    {
        "CONTAINER_NOT_ALLOWED" or "CONTAINER_PROTECTED" or "CONTAINER_NOT_FOUND" => DockerRefusal(code),
        "CONTAINER_BUSY" => "Le connecteur exécute déjà une commande sur ce conteneur.",
        "UNEXPECTED_STATE" => "Docker a répondu, mais le conteneur n'est pas dans l'état attendu.",
        "DOCKER_ERROR" => "Docker a refusé la commande.",
        "DOCKER_UNREACHABLE" or "DOCKER_UNAVAILABLE" => "Docker ne répond pas sur l'hôte du connecteur : commande non exécutée.",
        "JOURNAL_UNAVAILABLE" => "Le journal du connecteur est illisible : commande refusée avant toute exécution.",
        "CONNECTOR_UNREACHABLE" => "Connecteur injoignable : commande non envoyée.",
        Associations.NotConfigured => "Aucun connecteur Docker n'est configuré pour le worker : commande non envoyée.",
        "CONNECTOR_MISMATCH" => "Le worker est relié à un autre connecteur que celui de cette liaison : commande non envoyée.",
        Associations.Expired => "Le worker ne l'a pas prise en charge dans les 2 minutes : commande non envoyée.",
        "STOP_TIMEOUT_TOO_LONG" => "Le délai d'arrêt propre du conteneur dépasse l'échéance du connecteur : arrêt refusé avant toute commande.",
        "IDEMPOTENCY_CONFLICT" => "Le connecteur connaît déjà cette opération avec un autre contenu : commande non exécutée.",
        "REQUEST_INVALID" => "Le connecteur a refusé la requête comme invalide : commande non exécutée.",
        "OPERATION_NOT_RECEIVED" => "Le connecteur n'a jamais reçu la commande.",
        "DOCKER_NO_RESPONSE" => "Docker n'a pas répondu après l'envoi.",
        "STATE_UNVERIFIED" => "L'état du conteneur n'a pas pu être relu après la commande.",
        "CONNECTOR_INTERRUPTED" => "Le connecteur a été interrompu pendant l'opération.",
        "RESULT_UNVERIFIED" => "Le journal du connecteur est resté illisible : l'issue n'a pas pu être vérifiée.",
        "JOURNAL_MISMATCH" => "Le journal du connecteur désigne un autre conteneur.",
        Interventions.JournalReset => "Le journal du connecteur a été recréé depuis la demande : l'issue n'a pas pu être vérifiée.",
        Interventions.RestoredNotSent => "En file dans la sauvegarde restaurée et absente du journal du connecteur : close sans envoi.",
        _ => "Le connecteur signale une erreur.",
    };

    public static string OutcomeCss(ProbeOutcome outcome) => outcome switch
    {
        ProbeOutcome.Pass => "badge-up", ProbeOutcome.Fail => "badge-down", _ => "badge-unknown",
    };

    public static string OutcomeLabel(ProbeOutcome outcome) => outcome switch
    {
        ProbeOutcome.Pass => "Réussi", ProbeOutcome.Fail => "Échec", _ => "Non concluant",
    };

    /// <summary>Détail d'un résultat : âge, durée, motif d'échec et fin de validité d'un certificat relevé.</summary>
    public static string ResultDetails(ProbeResult result, DateTimeOffset now)
    {
        var details = $"{Ago(result.ObservedAt, now)} · {result.DurationMs} ms";
        if (result.Outcome != ProbeOutcome.Pass)
            details += $" · {ProbeErrors.Label(result.ErrorCode, result.HttpStatus)}";
        if (result.TlsNotAfter is { } notAfter)
            details += $" · certificat valable jusqu’au {notAfter.ToString("d MMMM yyyy", French)}";
        return details;
    }

    /// <summary>État visuel d'un service pour ses bulle, ligne et pouls : suspendu, en panne, disponible ou inconnu.</summary>
    public static string StateCss(ServiceStatus status, ServiceMode mode) => mode == ServiceMode.Suspended ? "is-paused"
        : status.Availability switch { Availability.Available => "is-up", Availability.Unavailable => "is-down", _ => "is-unknown" };

    /// <summary>
    /// Pouls d'un service : une barre par contrôle réel, la plus récente à droite, hauteur logarithmique rapportée à la plus
    /// longue durée affichée (un délai dépassé n'écrase pas les contrôles ordinaires) ; échec en rouge ; contrôle non
    /// concluant en tiret flottant, distinct par la forme ; emplacement sans contrôle en trait au sol. Décoratif : l'état est
    /// dit par un texte voisin et, sur la fiche, par la légende chiffrée et le tableau des valeurs.
    /// </summary>
    public static IHtmlContent Beats(IReadOnlyList<Beat> beats, int count)
    {
        var shown = beats.TakeLast(count).ToList();
        var longest = Math.Max(1, shown.Count == 0 ? 1 : shown.Max(b => b.DurationMs));
        var svg = new StringBuilder($"""<svg class="pulse" viewBox="0 0 {count * 4} 20" preserveAspectRatio="none" aria-hidden="true" focusable="false">""");
        for (var i = 0; i < count; i++)
        {
            var slot = i - (count - shown.Count);
            if (slot < 0)
            {
                svg.Append($"""<rect class="pulse-none" x="{i * 4}" y="19" width="2.5" height="1"/>""");
                continue;
            }
            var beat = shown[slot];
            if (beat.Outcome == ProbeOutcome.ErrorInternal)
            {
                svg.Append($"""<rect class="pulse-unknown" x="{i * 4}" y="8" width="2.5" height="4"/>""");
                continue;
            }
            var height = Math.Round(Math.Max(3, 20 * Math.Log(1 + beat.DurationMs) / Math.Log(1 + longest)), 1);
            svg.Append($"""<rect class="{(beat.Outcome == ProbeOutcome.Fail ? "pulse-bar pulse-fail" : "pulse-bar")}" x="{i * 4}" y="{Num(20 - height)}" width="2.5" height="{Num(height)}"/>""");
        }
        return new HtmlString(svg.Append("</svg>").ToString());

        static string Num(double value) => value.ToString("0.#", CultureInfo.InvariantCulture);
    }

    /// <summary>Issue d'un contrôle dans le tableau des valeurs du pouls.</summary>
    public static string BeatOutcome(ProbeOutcome outcome) =>
        outcome switch { ProbeOutcome.Pass => "réussi", ProbeOutcome.Fail => "échec", _ => "non concluant" };

    /// <summary>Légende du pouls : « le plus long 120 ms · 2 échecs », ou l'absence de contrôle.</summary>
    public static string BeatsSummary(IReadOnlyList<Beat> beats)
    {
        if (beats.Count == 0)
            return "aucun contrôle depuis 24 heures";
        var failures = beats.Count(b => b.Outcome == ProbeOutcome.Fail);
        var unknown = beats.Count(b => b.Outcome == ProbeOutcome.ErrorInternal);
        return string.Join(" · ", new[]
        {
            $"{beats.Count} contrôle{(beats.Count > 1 ? "s" : "")}",
            $"le plus long {beats.Max(b => b.DurationMs)} ms",
            failures == 0 ? "aucun échec" : $"{failures} échec{(failures > 1 ? "s" : "")}",
            unknown == 0 ? null : $"{unknown} non concluant{(unknown > 1 ? "s" : "")}",
        }.OfType<string>());
    }

    /// <summary>Valeur de l'attribut data-theme.</summary>
    public static string Css(this Theme theme) => theme.ToString().ToLowerInvariant();

    /// <summary>Icône décorative : le sens est toujours porté par un texte voisin.</summary>
    public static IHtmlContent Icon(string path, int size = 18, double stroke = 2) => new HtmlString(
        $"""<svg width="{size}" height="{size}" viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="{stroke.ToString(CultureInfo.InvariantCulture)}" stroke-linecap="round" stroke-linejoin="round" aria-hidden="true" focusable="false"><path d="{path}"/></svg>""");
}

public enum FieldKind { Text, Secret, Number, TextArea, Select }

/// <summary>
/// Champ de formulaire du socle : libellé, consigne, erreur associée, masquage des secrets (REQ-ACC03).
/// ShowFor limite l'affichage à certains types de sonde (« Tcp Tls »), sans effet sur la validation serveur.
/// </summary>
public sealed record Field(string Name, string Label, string Autocomplete = "off", string? Help = null,
    FieldKind Kind = FieldKind.Text, string? Value = null, int? MaxLength = null, bool Autofocus = false, bool Required = true,
    int? Min = null, int? Max = null, IReadOnlyList<(string Value, string Label)>? Options = null, string? ShowFor = null);

/// <summary>Thème et réduction des animations choisis pour l'instance (REQ-U08) ; clair par défaut avant l'initialisation.</summary>
public sealed class Appearance(HomeOpsDbContext db)
{
    private (Theme Theme, bool ReduceMotion)? current;

    /// <summary>Thème et réduction des animations de l'instance, lus une fois par requête (gabarit et page des réglages).</summary>
    public async Task<(Theme Theme, bool ReduceMotion)> CurrentAsync(CancellationToken ct)
    {
        if (current is { } known)
            return known;
        var settings = await db.InstanceSettings.AsNoTracking()
            .Select(s => new { s.ThemeDefault, s.ReduceMotion }).FirstOrDefaultAsync(ct);
        return (current = settings is null ? (Theme.Light, false) : (settings.ThemeDefault, settings.ReduceMotion)).Value;
    }
}
