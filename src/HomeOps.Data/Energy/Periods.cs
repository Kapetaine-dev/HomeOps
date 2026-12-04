using Microsoft.EntityFrameworkCore;

namespace HomeOps.Data.Energy;

/// <summary>Énergie d'une période : kWh connus (null si aucun), dont la part répartie par estimation, et complétude du total.</summary>
public sealed record EnergyTotal(decimal? Kwh, decimal EstimatedKwh, bool HasEstimate, bool Complete);

public sealed record EnergyDay(DateOnly Date, EnergyTotal Energy, bool InProgress);

/// <summary>
/// Jours calendaires, le dernier en cours. Le total est mesuré sur toute la période : un trou à cheval sur minuit y compte
/// sans être réparti, et seule sa borne de début peut être estimée.
/// </summary>
public sealed record EnergyDays(EnergyTotal Total, IReadOnlyList<EnergyDay> Days);

/// <summary>Puissance moyenne d'une tranche de 5 min ; null dans un trou, jamais zéro.</summary>
public sealed record PowerPoint(DateTimeOffset At, decimal? PowerW);

/// <summary>24 h glissantes : énergie, courbe de puissance et part du temps couverte par une collecte continue.</summary>
public sealed record EnergyLast24Hours(EnergyTotal Energy, IReadOnlyList<PowerPoint> Curve, double PowerCoverage);

/// <summary>
/// Calcul des périodes à la lecture, sans modifier les deltas bruts (spec §11.3, DEC09, DEC10). Un intervalle valide contenu
/// dans une période lui appartient ; un intervalle continu à cheval sur sa borne est réparti au prorata des secondes, part
/// estimée ; un trou ou un intervalle invalide ne l'est jamais et rend la période partielle. Une borne exacte appartient au
/// jour qui commence. Les jours suivent le fuseau de l'instance (23 ou 25 h au changement d'heure).
/// </summary>
public static class Periods
{
    public static readonly TimeSpan CurveStep = TimeSpan.FromMinutes(5);
    public const int MaxDays = 30;
    private static readonly TimeSpan Window = TimeSpan.FromHours(24);

    public static async Task<EnergyLast24Hours> Last24HoursAsync(this HomeOpsDbContext db, Guid sourceId, DateTimeOffset now, CancellationToken ct)
    {
        now = now.ToUniversalTime();
        var from = now - Window;
        var start = CurveStart(now);
        var readings = await db.EnergyReadings.AsNoTracking()
            .Where(r => r.SourceId == sourceId && r.ObservedAt > start && r.ObservedAt <= now)
            .OrderBy(r => r.ObservedAt).ToListAsync(ct);
        return Last24Hours(readings, await IntervalsAsync(db, sourceId, from, now, ct), now);
    }

    public static async Task<EnergyDays> DaysAsync(this HomeOpsDbContext db, Guid sourceId, int count, DateTimeOffset now, CancellationToken ct)
    {
        now = now.ToUniversalTime();
        var zone = await db.ZoneAsync(ct);
        var from = DayStart(Today(now, zone).AddDays(1 - count), zone);
        return Days(await IntervalsAsync(db, sourceId, from, now, ct), count, now, zone);
    }

    /// <summary>
    /// 24 h glissantes ; courbe en tranches de 5 min (289 points au plus, DEC10). Une tranche touchée par un trou reste vide ; un
    /// relevé fictif, juste continu avec le début de la première tranche, y fait voir un trou commencé plus tôt.
    /// </summary>
    public static EnergyLast24Hours Last24Hours(IReadOnlyList<EnergyReading> readings, IReadOnlyList<EnergyInterval> intervals, DateTimeOffset now)
    {
        var (from, required, start) = (now - Window, now - Readings.Continuity, CurveStart(now));
        var gaps = new List<(DateTimeOffset From, DateTimeOffset To)>();
        long covered = 0;
        var (previous, broken) = (start, false);
        foreach (var reading in readings.Where(r => r.ObservedAt > start).OrderBy(r => r.ObservedAt))
        {
            if (reading.Quality != ReadingQuality.Valid)
            {
                broken = true;
                continue;
            }
            if (broken || reading.ObservedAt - previous > Readings.Continuity)
                gaps.Add((previous, reading.ObservedAt));
            else
                covered += Overlap(previous, reading.ObservedAt, from, required);
            (previous, broken) = (reading.ObservedAt, false);
        }

        var averages = readings.Where(r => r.Quality == ReadingQuality.Valid && r.ObservedAt >= from)
            .GroupBy(r => Floor(r.ObservedAt)).ToDictionary(g => g.Key, g => (decimal?)g.Average(r => r.PowerW!.Value));
        var curve = new List<PowerPoint>();
        for (var at = Floor(from); at < now; at += CurveStep)
        {
            var gap = gaps.Any(g => g.From < at + CurveStep && g.To > at);
            curve.Add(new PowerPoint(at, gap ? null : averages.GetValueOrDefault(at)));
        }
        return new EnergyLast24Hours(Measure(intervals, from, now, required).Total(), curve, (double)covered / (required - from).Ticks);
    }

    /// <summary>count jours calendaires (1 à 30) terminés par le jour courant, en cours et couvert jusqu'au seuil de fraîcheur.</summary>
    public static EnergyDays Days(IReadOnlyList<EnergyInterval> intervals, int count, DateTimeOffset now, TimeZoneInfo zone)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(count, 1);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(count, MaxDays);
        var today = Today(now, zone);
        var windows = Enumerable.Range(1 - count, count).Select(offset => today.AddDays(offset))
            .Select(day => (Day: day, From: DayStart(day, zone), To: DayStart(day.AddDays(1), zone))).ToList();
        var required = Max(windows[^1].From, now - Readings.Continuity);
        var total = Measure(intervals, windows[0].From, windows[^1].To, required);
        return new EnergyDays(total.Total(), windows.Select(w =>
            new EnergyDay(w.Day, Measure(intervals, w.From, w.To, w.Day == today ? required : w.To).Total(), w.Day == today)).ToList());
    }

    /// <summary>
    /// Début du jour civil en UTC : minuit local, ou la première minute valide si un changement d'heure saute minuit ; un minuit
    /// répété compte dès sa première occurrence.
    /// </summary>
    public static DateTimeOffset DayStart(DateOnly day, TimeZoneInfo zone)
    {
        var local = day.ToDateTime(TimeOnly.MinValue);
        while (zone.IsInvalidTime(local))
            local = local.AddMinutes(1);
        var offset = zone.IsAmbiguousTime(local) ? zone.GetAmbiguousTimeOffsets(local).Max() : zone.GetUtcOffset(local);
        return new DateTimeOffset(local, offset).ToUniversalTime();
    }

    private static DateTimeOffset CurveStart(DateTimeOffset now) => Floor(now - Window) - Readings.Continuity;

    private static DateOnly Today(DateTimeOffset now, TimeZoneInfo zone) => DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(now, zone).DateTime);

    private static Task<List<EnergyInterval>> IntervalsAsync(HomeOpsDbContext db, Guid sourceId, DateTimeOffset from, DateTimeOffset to,
        CancellationToken ct) =>
        db.EnergyIntervals.AsNoTracking().Where(i => i.SourceId == sourceId && i.StartAt < to && i.EndAt > from)
            .Select(i => new EnergyInterval { StartAt = i.StartAt, EndAt = i.EndAt, DeltaWh = i.DeltaWh, Quality = i.Quality, IsContinuous = i.IsContinuous })
            .ToListAsync(ct);

    /// <summary>Énergie attribuée à [from, to[ ; complète si les intervalles attribués couvrent [from, required].</summary>
    private static Sum Measure(IEnumerable<EnergyInterval> intervals, DateTimeOffset from, DateTimeOffset to, DateTimeOffset required)
    {
        decimal? wh = null;
        decimal estimated = 0;
        var hasEstimate = false;
        long covered = 0;
        foreach (var i in intervals)
        {
            if (i.EndAt <= from || i.StartAt >= to || i.Quality != IntervalQuality.Valid)
                continue;
            var (start, end) = (Max(i.StartAt, from), Min(i.EndAt, to));
            var whole = start == i.StartAt && end == i.EndAt;
            if (!whole && !i.IsContinuous)
                continue;
            var part = whole ? i.DeltaWh : Cumulative(i, end) - Cumulative(i, start);
            wh = (wh ?? 0) + part;
            if (!whole)
                (estimated, hasEstimate) = (estimated + part, true);
            covered += Overlap(start, end, from, required);
        }
        return new Sum(wh, estimated, hasEstimate, wh is not null && covered >= (required - from).Ticks);
    }

    /// <summary>Énergie de l'intervalle écoulée à t, à puissance moyenne constante ; égale au delta à la fin (solde à la dernière part).</summary>
    private static decimal Cumulative(EnergyInterval i, DateTimeOffset t) =>
        t >= i.EndAt ? i.DeltaWh : t <= i.StartAt ? 0 : i.DeltaWh * (t - i.StartAt).Ticks / (i.EndAt - i.StartAt).Ticks;

    private static long Overlap(DateTimeOffset start, DateTimeOffset end, DateTimeOffset from, DateTimeOffset to) =>
        Math.Max(0, (Min(end, to) - Max(start, from)).Ticks);

    private static DateTimeOffset Floor(DateTimeOffset t) => new(t.UtcTicks - t.UtcTicks % CurveStep.Ticks, TimeSpan.Zero);
    private static DateTimeOffset Max(DateTimeOffset a, DateTimeOffset b) => a > b ? a : b;
    private static DateTimeOffset Min(DateTimeOffset a, DateTimeOffset b) => a < b ? a : b;

    private readonly record struct Sum(decimal? Wh, decimal EstimatedWh, bool HasEstimate, bool Complete)
    {
        public EnergyTotal Total() => new(Wh / 1000, EstimatedWh / 1000, HasEstimate, Complete);
    }
}
