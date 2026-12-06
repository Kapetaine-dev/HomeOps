using HomeOps.Data;
using HomeOps.Data.Energy;
using Microsoft.AspNetCore.Html;
using Microsoft.EntityFrameworkCore;

namespace HomeOps.Web;

/// <summary>Période du détail énergie (DEC10) : 24 h en puissance, 7 ou 30 jours en énergie quotidienne.</summary>
public sealed record EnergyRange(string Key, string Short, string Label, int Days)
{
    public static readonly EnergyRange Day = new("24h", "24 h", "24 dernières heures", 0);
    public static readonly EnergyRange Week = new("7d", "7 j", "7 derniers jours", 7);
    public static readonly EnergyRange Month = new("30d", "30 j", "30 derniers jours", Periods.MaxDays);
    public static readonly EnergyRange[] All = [Day, Week, Month];

    /// <summary>Période demandée : 24 h par défaut, null si inconnue.</summary>
    public static EnergyRange? Parse(string? key) => string.IsNullOrEmpty(key) ? Day : All.FirstOrDefault(r => r.Key == key);
}

/// <summary>
/// Source consultée (ENE-02) : valeur actuelle, dernier relevé et tarif actuel, celui des Réglages, appliqué à toute période et
/// à toute source (REQ-E08 : un seul tarif, « au tarif actuel »).
/// </summary>
public sealed record EnergySummary(EnergySource Source, EnergyNow Now, EnergyReading? LastReading, decimal? TariffEurPerKwh)
{
    public bool Simulated => Source.Kind == EnergySourceKind.Simulated;

    /// <summary>Mesure périmée : source active dont le dernier relevé est en échec ou plus vieux que le seuil de fraîcheur.</summary>
    public bool Stale => Source.Enabled && LastReading is not null && Now.IsStale;

    public decimal? Cost(decimal? kwh) => Tariff.Cost(kwh, TariffEurPerKwh);

    /// <summary>Fraîcheur (§11.4) : jamais de zéro injecté ; la dernière valeur valide reste datée, avec le motif d'un échec.</summary>
    public string Freshness(DateTimeOffset now, TimeZoneInfo zone)
    {
        if (LastReading is null)
            return "aucun relevé pour l’instant";
        if (!Now.IsStale)
            return $"dernier relevé {Ui.Ago(LastReading.ObservedAt, now)}";
        var value = Now.ObservedAt is { } at ? $"dernière valeur : {Ui.Watts(Now.PowerW!.Value)} W le {at.Local(zone)}" : "aucune valeur valide";
        return LastReading.Quality == ReadingQuality.Valid ? value : $"{value} ; dernier relevé en échec : {Ui.EnergyError(LastReading.ErrorCode)}";
    }

    public static string Describe(EnergySource source) =>
        $"{source.DeviceIdentity} · {(source.Kind == EnergySourceKind.Simulated ? "simulateur du lab" : "prise réelle")} · {(source.Enabled ? "activée" : "désactivée")}";
}

/// <summary>Détail énergie (spec §12.4) : une seule source à la fois, jamais additionnée à une autre (REQ-E09).</summary>
public sealed record EnergyPage(EnergyRange Range, Guid? Requested, EnergySummary? Summary, EnergyLast24Hours? Hours, EnergyDays? Days,
    IReadOnlyList<EnergySource> Others, DateTimeOffset Now, TimeZoneInfo Zone)
{
    public EnergyTotal? Total => Hours?.Energy ?? Days?.Total;

    /// <summary>Aucune mesure sur la période : « aucune donnée », jamais une courbe à zéro (§12.3).</summary>
    public bool Empty => Total?.Kwh is null && (Hours?.Curve.All(p => p.PowerW is null) ?? Days!.Days.All(d => d.Energy.Kwh is null));

    /// <summary>Trous de la courbe ; la tranche courante d'une mesure fraîche est en cours, pas manquante.</summary>
    public IReadOnlyList<Range> Gaps => Hours is null ? [] : Charts.Gaps([.. Hours.Curve.Select(p => p.PowerW)], !Summary!.Now.IsStale);

    public PowerPoint? Peak => Hours?.Curve.Where(p => p.PowerW is not null).MaxBy(p => p.PowerW);

    public EnergyDay? Highest => Days?.Days.Where(d => d.Energy.Kwh is not null).MaxBy(d => d.Energy.Kwh);

    public decimal Scale => Hours is null ? Charts.Scale(Highest?.Energy.Kwh ?? 0, 0.1m) : Charts.Scale(Peak?.PowerW ?? 0, 50m);

    public string Unit => Hours is null ? "kWh" : "W";

    public string Format(decimal value) => Hours is null ? Ui.Kwh(value) : Ui.Watts(value);

    /// <summary>Graphique et sa description textuelle (REQ-ACC01) : échelle, maximum et nombre de trous.</summary>
    public IHtmlContent Chart()
    {
        if (Hours is not null)
        {
            var gaps = Gaps;
            var count = gaps.Count switch { 0 => "aucune période", 1 => "1 période", var n => $"{n} périodes" };
            return Charts.Power([.. Hours.Curve.Select(p => p.PowerW)], Scale, gaps,
                $"Puissance moyenne par tranche de 5 min sur les {Range.Label}, de 0 à {Ui.Watts(Scale)} W : pic {Ui.Watts(Peak!.PowerW!.Value)} W, {count} sans relevé.");
        }
        var missing = Days!.Days.Count(d => d.Energy.Kwh is null) switch { 0 => "aucun jour", 1 => "1 jour", var n => $"{n} jours" };
        return Charts.Days(Days.Days, Scale,
            $"Consommation par jour sur les {Range.Label}, de 0 à {Ui.Kwh(Scale)} kWh : jour le plus élevé {Ui.Kwh(Highest!.Energy.Kwh!.Value)} kWh, {missing} sans relevé.");
    }

    /// <summary>Repères de l'axe horizontal : toutes les 6 h, ou chaque jour (un sur cinq sur 30 jours).</summary>
    public IReadOnlyList<string> Ticks => Hours is { } hours
        ? [.. Enumerable.Range(0, 5).Select(k => (hours.Curve[0].At + TimeSpan.FromHours(6 * k)).Local(Zone, "HH:mm"))]
        : [.. Days!.Days.Select((d, i) => Days.Days.Count <= 7 ? d.Date.ToString("ddd", Ui.French)
            : (Days.Days.Count - 1 - i) % 5 == 0 ? d.Date.ToString("dd/MM", Ui.French) : "")];

    public string Coverage => Hours is { } hours
        ? $"Puissance relevée sur {(int)(hours.PowerCoverage * 100)} % des {Range.Label}."
        : $"{Days!.Days.Count(d => d.Energy.Complete) switch { 0 => "Aucun jour", 1 => "1 jour", var n => $"{n} jours" }} sur {Days.Days.Count} sans trou de collecte, jour en cours compris.";

    /// <summary>Plage horaire : « de 11:00 à 11:10 » aujourd'hui, « du 02/12 12:00 au 03/12 10:00 » sinon.</summary>
    public string Span(DateTimeOffset from, DateTimeOffset to)
    {
        var today = Now.Local(Zone, "dd/MM");
        return from.Local(Zone, "dd/MM") == today && to.Local(Zone, "dd/MM") == today
            ? $"de {from.Local(Zone, "HH:mm")} à {to.Local(Zone, "HH:mm")}"
            : $"du {from.Local(Zone, "dd/MM HH:mm")} au {to.Local(Zone, "dd/MM HH:mm")}";
    }

    public string Span(Range gap) => Span(Hours!.Curve[gap.Start].At, Hours.Curve[gap.End.Value - 1].At + Periods.CurveStep);

    public static string State(EnergyDay day) => day.Energy.Kwh is null ? "pas de relevé"
        : (day.InProgress ? day.Energy.Complete ? "en cours" : "en cours, partiel" : day.Energy.Complete ? "complet" : "partiel")
          + (day.Energy.HasEstimate ? $", dont {Ui.Kwh(day.Energy.EstimatedKwh)} kWh estimés" : "");

    public string Link(EnergyRange range, Guid? source = null) =>
        $"/energy?period={range.Key}{((source ?? Requested) is { } id ? $"&source={id}" : "")}";
}

public static class EnergyViews
{
    /// <summary>Source demandée, sinon celle des Réglages (active, sinon configurée en dernier) ; null si elle n'existe pas.</summary>
    public static async Task<EnergySummary?> SummaryAsync(this HomeOpsDbContext db, Guid? sourceId, DateTimeOffset now, CancellationToken ct)
    {
        var latest = await db.LatestAsync(ct);
        var source = sourceId is { } id ? await db.EnergySources.AsNoTracking().SingleOrDefaultAsync(s => s.Id == id, ct) : latest;
        if (source is null)
            return null;
        var last = await db.EnergyReadings.AsNoTracking().Where(r => r.SourceId == source.Id)
            .OrderByDescending(r => r.ObservedAt).FirstOrDefaultAsync(ct);
        return new EnergySummary(source, await db.CurrentAsync(source.Id, now, ct), last, latest!.TariffEurPerKwh);
    }

    /// <summary>Détail d'une période ; null si la source demandée n'existe pas.</summary>
    public static async Task<EnergyPage?> PageAsync(this HomeOpsDbContext db, EnergyRange range, Guid? sourceId, DateTimeOffset now,
        CancellationToken ct)
    {
        var zone = await db.ZoneAsync(ct);
        var summary = await db.SummaryAsync(sourceId, now, ct);
        if (summary is null)
            return sourceId is null ? new EnergyPage(range, null, null, null, null, [], now, zone) : null;
        var id = summary.Source.Id;
        var others = await db.EnergySources.AsNoTracking()
            .Where(s => s.Id != id && (s.Enabled || db.EnergyReadings.Any(r => r.SourceId == s.Id)))
            .OrderByDescending(s => s.Enabled).ThenByDescending(s => s.ConfiguredAt).ToListAsync(ct);
        return new EnergyPage(range, sourceId, summary,
            range.Days == 0 ? await db.Last24HoursAsync(id, now, ct) : null,
            range.Days > 0 ? await db.DaysAsync(id, range.Days, now, ct) : null, others, now, zone);
    }
}
