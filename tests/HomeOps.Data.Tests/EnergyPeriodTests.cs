using System.Globalization;
using HomeOps.Data.Energy;

namespace HomeOps.Data.Tests;

/// <summary>Heure de Paris, fuseau par défaut de l'instance.</summary>
internal static class Paris
{
    public static readonly TimeZoneInfo Zone = TimeZoneInfo.FindSystemTimeZoneById("Europe/Paris");

    public static DateTimeOffset At(int month, int day, int hour, int minute, int second = 0)
    {
        var local = new DateTime(2026, month, day, hour, minute, second);
        return new DateTimeOffset(local, Zone.GetUtcOffset(local));
    }
}

/// <summary>REC23 et REC24, DEC09 et DEC10 : répartition à minuit, trous, changements d'heure, courbe 24 h et coût.</summary>
public sealed class EnergyPeriodTests
{
    private static EnergyInterval Interval(DateTimeOffset start, DateTimeOffset end, decimal wh, bool continuous = true,
        IntervalQuality quality = IntervalQuality.Valid) =>
        new() { StartAt = start, EndAt = end, DeltaWh = wh, IsContinuous = continuous, Quality = quality };

    /// <summary>Collecte continue de from à to : un intervalle de 60 s et 1 Wh par minute.</summary>
    private static List<EnergyInterval> Chain(DateTimeOffset from, DateTimeOffset to) =>
        Enumerable.Range(0, (int)(to - from).TotalMinutes).Select(k => Interval(from.AddMinutes(k), from.AddMinutes(k + 1), 1)).ToList();

    [Fact]
    public void Continuous_interval_across_midnight_is_split_into_estimated_halves()
    {
        var days = Periods.Days([Interval(Paris.At(12, 2, 23, 59, 30), Paris.At(12, 3, 0, 0, 30), 60)], 2, Paris.At(12, 3, 0, 1), Paris.Zone);

        Assert.Equal<decimal?>([0.030m, 0.030m], days.Days.Select(d => d.Energy.Kwh));
        Assert.All(days.Days, d => Assert.True(d.Energy.HasEstimate));
        Assert.Equal([false, true], days.Days.Select(d => d.InProgress));
        Assert.Equal(new EnergyTotal(0.060m, 0, false, false), days.Total);
    }

    [Fact]
    public void Day_covered_by_continuous_collection_is_complete_with_its_estimated_parts()
    {
        var day = Periods.Days(Chain(Paris.At(12, 1, 23, 59, 30), Paris.At(12, 3, 0, 0, 30)), 2, Paris.At(12, 3, 12, 0), Paris.Zone).Days[0];

        Assert.Equal(new EnergyTotal(1.440m, 0.001m, true, true), day.Energy);
    }

    [Fact]
    public void Gap_across_midnight_is_measured_but_never_split()
    {
        var days = Periods.Days([Interval(Paris.At(12, 2, 23, 55), Paris.At(12, 3, 0, 5), 60, continuous: false)], 2, Paris.At(12, 3, 0, 6), Paris.Zone);

        Assert.All(days.Days, d => Assert.Equal(new EnergyTotal(null, 0, false, false), d.Energy));
        Assert.Equal(new EnergyTotal(0.060m, 0, false, false), days.Total);
    }

    [Fact]
    public void Gap_across_midnight_leaves_both_days_partial_but_the_period_measured()
    {
        var chain = Chain(Paris.At(12, 1, 0, 0), Paris.At(12, 3, 12, 0));
        chain.RemoveAll(i => i.StartAt >= Paris.At(12, 1, 23, 55) && i.StartAt < Paris.At(12, 2, 0, 5));
        chain.Add(Interval(Paris.At(12, 1, 23, 55), Paris.At(12, 2, 0, 5), 10, continuous: false));

        var days = Periods.Days(chain, 3, Paris.At(12, 3, 12, 0), Paris.Zone);

        Assert.Equal([new EnergyTotal(1.435m, 0, false, false), new EnergyTotal(1.435m, 0, false, false), new EnergyTotal(0.720m, 0, false, true)],
            days.Days.Select(d => d.Energy));
        Assert.Equal(new EnergyTotal(3.600m, 0, false, true), days.Total);
    }

    [Fact]
    public void Reading_at_midnight_bounds_the_days()
    {
        var days = Periods.Days([Interval(Paris.At(12, 2, 23, 59), Paris.At(12, 3, 0, 0), 1), Interval(Paris.At(12, 3, 0, 0), Paris.At(12, 3, 0, 1), 2)],
            2, Paris.At(12, 3, 0, 2), Paris.Zone);

        Assert.Equal<decimal?>([0.001m, 0.002m], days.Days.Select(d => d.Energy.Kwh));
        Assert.False(days.Total.HasEstimate);
    }

    [Fact]
    public void Implausible_interval_is_excluded_and_leaves_the_day_partial()
    {
        var chain = Chain(Paris.At(12, 2, 0, 0), Paris.At(12, 3, 0, 0));
        chain[600] = Interval(chain[600].StartAt, chain[600].EndAt, 500, quality: IntervalQuality.Implausible);

        Assert.Equal(new EnergyTotal(1.439m, 0, false, false), Periods.Days(chain, 2, Paris.At(12, 3, 12, 0), Paris.Zone).Days[0].Energy);
    }

    [Theory]
    [InlineData(3, 29, 23, 23, "1.380")]
    [InlineData(10, 25, 22, 25, "1.500")]
    public void Civil_days_last_23_or_25_hours_at_daylight_saving_changes(int month, int day, int startUtcHour, int hours, string kwh)
    {
        var date = new DateOnly(2026, month, day);
        var (start, end) = (Periods.DayStart(date, Paris.Zone), Periods.DayStart(date.AddDays(1), Paris.Zone));

        Assert.Equal(new DateTimeOffset(2026, month, day - 1, startUtcHour, 0, 0, TimeSpan.Zero), start);
        Assert.Equal(TimeSpan.FromHours(hours), end - start);
        Assert.Equal(new EnergyTotal(decimal.Parse(kwh, CultureInfo.InvariantCulture), 0, false, true),
            Periods.Days(Chain(start, end), 2, end.AddHours(12), Paris.Zone).Days[0].Energy);
    }

    [Fact]
    public void Skipped_or_repeated_midnight_still_bounds_the_day()
    {
        // Heure d'été à minuit le 6 septembre (00:00 → 01:00), retour à 01:00 le 5 avril (01:00 → 00:00).
        var rule = TimeZoneInfo.AdjustmentRule.CreateAdjustmentRule(new DateTime(2000, 1, 1), new DateTime(2099, 12, 31), TimeSpan.FromHours(1),
            TimeZoneInfo.TransitionTime.CreateFixedDateRule(new DateTime(1, 1, 1, 0, 0, 0), 9, 6),
            TimeZoneInfo.TransitionTime.CreateFixedDateRule(new DateTime(1, 1, 1, 1, 0, 0), 4, 5));
        var zone = TimeZoneInfo.CreateCustomTimeZone("Test/Minuit", TimeSpan.FromHours(-4), "Minuit", "Minuit", "Minuit été", [rule]);
        var (september, april) = (new DateOnly(2026, 9, 6), new DateOnly(2026, 4, 5));

        Assert.Equal(new DateTimeOffset(2026, 9, 6, 4, 0, 0, TimeSpan.Zero), Periods.DayStart(september, zone));
        Assert.Equal(TimeSpan.FromHours(23), Periods.DayStart(september.AddDays(1), zone) - Periods.DayStart(september, zone));
        Assert.Equal(new DateTimeOffset(2026, 4, 5, 3, 0, 0, TimeSpan.Zero), Periods.DayStart(april, zone));
        Assert.Equal(TimeSpan.FromHours(25), Periods.DayStart(april.AddDays(1), zone) - Periods.DayStart(april, zone));
        Assert.Equal(2, Periods.Days([], 2, new DateTimeOffset(2026, 9, 6, 12, 0, 0, TimeSpan.Zero), zone).Days.Count);
    }

    [Fact]
    public void Ten_minutes_of_silence_leave_a_gap_in_the_power_curve_but_not_in_the_measured_total()
    {
        var now = new DateTimeOffset(2026, 12, 3, 12, 0, 30, TimeSpan.Zero);
        var (silenceFrom, silenceTo) = (now.AddHours(-6), now.AddHours(-6).AddMinutes(10));
        var readings = Enumerable.Range(0, 24 * 60 + 5).Select(k => now.AddMinutes(-k)).Where(at => at <= silenceFrom || at >= silenceTo)
            .OrderBy(at => at).Select((at, k) => new EnergyReading { ObservedAt = at, PowerW = 100, TotalWh = 10_000 + k, Quality = ReadingQuality.Valid })
            .ToList();
        var intervals = readings.Zip(readings.Skip(1),
            (a, b) => Interval(a.ObservedAt, b.ObservedAt, 1, continuous: b.ObservedAt - a.ObservedAt <= Readings.Continuity)).ToList();

        var day = Periods.Last24Hours(readings, intervals, now);

        Assert.Equal(289, day.Curve.Count);
        Assert.Equal<DateTimeOffset>([silenceFrom.AddSeconds(-30), silenceFrom.AddSeconds(270), silenceFrom.AddSeconds(570)],
            day.Curve.Where(p => p.PowerW is null).Select(p => p.At));
        Assert.All(day.Curve.Where(p => p.PowerW is not null), p => Assert.Equal(100m, p.PowerW));
        Assert.Equal((86_400d - 125 - 600) / (86_400 - 125), day.PowerCoverage, 9);
        Assert.Equal(new EnergyTotal(1.431m, 0, false, true), day.Energy);
    }

    [Fact]
    public void Silence_across_the_window_start_empties_the_resumption_slot()
    {
        var now = new DateTimeOffset(2026, 12, 3, 12, 0, 30, TimeSpan.Zero);
        var resumption = now.AddHours(-24).AddMinutes(2);
        var readings = Enumerable.Range(0, (int)(now - resumption).TotalMinutes + 1)
            .Select(k => new EnergyReading { ObservedAt = resumption.AddMinutes(k), PowerW = 100, TotalWh = 10_000 + k, Quality = ReadingQuality.Valid })
            .ToList();

        var curve = Periods.Last24Hours(readings, [], now).Curve;

        Assert.Null(curve[0].PowerW);
        Assert.Equal(100m, curve[1].PowerW);
    }

    [Fact]
    public void Rolling_window_prorates_only_a_continuous_interval_across_its_start()
    {
        var now = new DateTimeOffset(2026, 12, 3, 12, 0, 0, TimeSpan.Zero);
        var from = now.AddHours(-24);

        var continuous = Periods.Last24Hours([], [Interval(from.AddSeconds(-30), from.AddSeconds(30), 60)], now);
        var gap = Periods.Last24Hours([], [Interval(from.AddSeconds(-30), from.AddSeconds(30), 60, continuous: false)], now);

        Assert.Equal(new EnergyTotal(0.030m, 0.030m, true, false), continuous.Energy);
        Assert.Equal(new EnergyTotal(null, 0, false, false), gap.Energy);
        Assert.All(gap.Curve, p => Assert.Null(p.PowerW));
        Assert.Equal(0d, gap.PowerCoverage);
    }

    [Fact]
    public void Cost_uses_the_current_tariff_and_is_rounded_for_display_only()
    {
        Assert.Equal(0.015m, Tariff.Cost(0.060m, 0.25m));
        Assert.Equal(0.02m, Tariff.Display(0.015m));
        Assert.Equal(0.018m, Tariff.Cost(0.060m, 0.30m));
        Assert.Equal(0m, Tariff.Cost(0.060m, 0m));
        Assert.Null(Tariff.Cost(0.060m, null));
        Assert.Null(Tariff.Cost(null, 0.25m));
    }

    [Theory]
    [InlineData("0", true)]
    [InlineData("0.25", true)]
    [InlineData("0.1234", true)]
    [InlineData("10", true)]
    [InlineData("-0.0001", false)]
    [InlineData("10.0001", false)]
    [InlineData("0.12345", false)]
    public void Tariff_lies_between_0_and_10_with_four_decimals(string eurPerKwh, bool valid) =>
        Assert.Equal(valid, Tariff.IsValid(decimal.Parse(eurPerKwh, CultureInfo.InvariantCulture)));
}
