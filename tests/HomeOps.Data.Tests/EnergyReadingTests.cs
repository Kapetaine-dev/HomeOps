using HomeOps.Data.Energy;
using Microsoft.EntityFrameworkCore;
using Npgsql;

namespace HomeOps.Data.Tests;

/// <summary>REC22, REC23 et REC26 (énergie) : référence, époques, intervalles, relevés refusés, sources séparées, concurrence, jeux du §11.4.</summary>
public sealed class EnergyReadingTests(PostgresFixture pg) : IClassFixture<PostgresFixture>
{
    private static readonly DateTimeOffset T0 = new(2026, 12, 3, 10, 0, 0, TimeSpan.Zero);
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private sealed class Lab(string connectionString)
    {
        public HomeOpsDbContext Db() => PostgresFixture.Context(connectionString);

        /// <summary>Nouvelle source active (3680 W au plus par défaut) ; la précédente est désactivée.</summary>
        public async Task<Guid> SourceAsync(EnergySourceKind kind = EnergySourceKind.Real)
        {
            await using var db = Db();
            await db.EnergySources.ExecuteUpdateAsync(s => s.SetProperty(x => x.Enabled, false), Ct);
            var source = new EnergySource
            {
                Id = Guid.CreateVersion7(), DeviceIdentity = $"shellypmmini-{kind}", Kind = kind, Enabled = true, ConfiguredAt = T0,
                Address = "192.0.2.50", TariffEurPerKwh = 0.25m, MaxPowerW = 3680,
            };
            db.EnergySources.Add(source);
            await db.SaveChangesAsync(Ct);
            return source.Id;
        }

        public async Task<EnergyReading?> RecordAsync(Guid sourceId, DateTimeOffset at, double? totalWh, double? powerW = 50, string? error = null)
        {
            await using var db = Db();
            return await db.RecordAsync(sourceId, new EnergySample(at, powerW, totalWh, error), Ct);
        }

        public async Task<T> QueryAsync<T>(Func<HomeOpsDbContext, Task<T>> query)
        {
            await using var db = Db();
            return await query(db);
        }

        public Task<List<EnergyEpoch>> EpochsAsync(Guid sourceId) =>
            QueryAsync(db => db.EnergyEpochs.Where(e => e.SourceId == sourceId).OrderBy(e => e.StartedAt).ToListAsync(Ct));

        public Task<List<EnergyInterval>> IntervalsAsync(Guid sourceId) =>
            QueryAsync(db => db.EnergyIntervals.Where(i => i.SourceId == sourceId).OrderBy(i => i.StartAt).ToListAsync(Ct));
    }

    private async Task<Lab> LabAsync(string name, string timezone = "Europe/Paris")
    {
        var database = await pg.CreateDatabaseAsync(name);
        await PostgresFixture.MigrateAsync(database);
        var lab = new Lab(database);
        await using var db = lab.Db();
        db.InstanceSettings.Add(new InstanceSettings { Timezone = timezone });
        await db.SaveChangesAsync(Ct);
        return lab;
    }

    [Fact]
    public async Task Reference_interval_reset_and_resumption_follow_the_contract()
    {
        var lab = await LabAsync("energy_contract");
        var source = await lab.SourceAsync();

        Assert.Equal(ReadingQuality.Valid, (await lab.RecordAsync(source, T0, 12_000))!.Quality);
        Assert.Empty(await lab.IntervalsAsync(source));
        await lab.RecordAsync(source, T0.AddSeconds(60), 12_060);
        await lab.RecordAsync(source, T0.AddSeconds(120), 5);
        await lab.RecordAsync(source, T0.AddSeconds(180), 15);

        var epochs = await lab.EpochsAsync(source);
        Assert.Equal([EpochReason.FirstReference, EpochReason.CounterReset], epochs.Select(e => e.Reason));
        Assert.Equal<DateTimeOffset?>([T0.AddSeconds(120), null], epochs.Select(e => e.EndedAt));
        var intervals = await lab.IntervalsAsync(source);
        Assert.Equal([60m, 10m], intervals.Select(i => i.DeltaWh));
        Assert.Equal([epochs[0].Id, epochs[1].Id], intervals.Select(i => i.EpochId));
        Assert.All(intervals, i => Assert.True(i.IsContinuous && i.Quality == IntervalQuality.Valid));
        Assert.Equal(0.015m, Tariff.Cost(intervals[0].DeltaWh / 1000, 0.25m));

        Assert.Equal(new EnergyTotal(0.070m, 0, false, false), (await lab.QueryAsync(db => db.DaysAsync(source, 1, T0.AddSeconds(200), Ct))).Total);
        Assert.Equal(0.070m, (await lab.QueryAsync(db => db.Last24HoursAsync(source, T0.AddSeconds(200), Ct))).Energy.Kwh);
    }

    [Fact]
    public async Task Invalid_or_failed_readings_never_produce_a_delta()
    {
        var lab = await LabAsync("energy_invalid");
        var source = await lab.SourceAsync();

        var timeout = await lab.RecordAsync(source, T0, null, null, "TIMEOUT");
        Assert.Equal((ReadingQuality.Error, "TIMEOUT", (Guid?)null), (timeout!.Quality, timeout.ErrorCode, timeout.EpochId));
        Assert.Empty(await lab.EpochsAsync(source));

        await lab.RecordAsync(source, T0.AddMinutes(1), 12_000);
        EnergyReading?[] refused =
        [
            await lab.RecordAsync(source, T0.AddMinutes(2), -5),
            await lab.RecordAsync(source, T0.AddMinutes(3), 12_010, powerW: null),
            await lab.RecordAsync(source, T0.AddMinutes(4), double.NaN),
            await lab.RecordAsync(source, T0.AddMinutes(5), 12_020, powerW: double.PositiveInfinity),
            await lab.RecordAsync(source, T0.AddMinutes(6), 1e12),
            await lab.RecordAsync(source, T0.AddMinutes(7), 12_030, error: "COUNTER_ERROR"),
            await lab.RecordAsync(source, T0.AddMinutes(7.5), 12_040, error: new string('X', 80)),
        ];
        Assert.Equal([Readings.OutOfRange, Readings.Incomplete, Readings.OutOfRange, Readings.OutOfRange, Readings.OutOfRange, "COUNTER_ERROR", new string('X', 64)],
            refused.Select(r => r!.ErrorCode));
        Assert.All(refused, r => Assert.True(r!.Quality != ReadingQuality.Valid && r.PowerW is null && r.TotalWh is null));
        Assert.Equal(new EnergyNow(50m, T0.AddMinutes(1), true), await lab.QueryAsync(db => db.CurrentAsync(source, T0.AddMinutes(7.75), Ct)));

        await lab.RecordAsync(source, T0.AddMinutes(8), 12_060);
        var interval = Assert.Single(await lab.IntervalsAsync(source));
        Assert.Equal((60m, false, IntervalQuality.Valid), (interval.DeltaWh, interval.IsContinuous, interval.Quality));
        Assert.Single(await lab.EpochsAsync(source));
        Assert.Equal(new EnergyNow(50m, T0.AddMinutes(8), false), await lab.QueryAsync(db => db.CurrentAsync(source, T0.AddMinutes(9), Ct)));
        Assert.True((await lab.QueryAsync(db => db.CurrentAsync(source, T0.AddMinutes(10).AddSeconds(6), Ct))).IsStale);
    }

    [Fact]
    public async Task Duplicate_late_or_unknown_source_readings_are_ignored()
    {
        var lab = await LabAsync("energy_ignored");
        var source = await lab.SourceAsync();

        // timestamptz garde la microseconde : un relevé plus fin y est ramené, son doublon ignoré.
        Assert.Equal(T0, (await lab.RecordAsync(source, T0.AddTicks(7), 12_000))!.ObservedAt);
        Assert.Null(await lab.RecordAsync(source, T0, 12_001));
        Assert.Null(await lab.RecordAsync(source, T0.AddTicks(9), 12_001));
        Assert.Null(await lab.RecordAsync(source, T0.AddSeconds(-1), 11_999));
        Assert.Null(await lab.RecordAsync(Guid.NewGuid(), T0.AddMinutes(1), 12_010));
        Assert.Equal(1, await lab.QueryAsync(db => db.EnergyReadings.CountAsync(Ct)));
    }

    [Fact]
    public async Task Implausible_delta_is_kept_apart_and_the_epoch_continues()
    {
        var lab = await LabAsync("energy_implausible");
        var source = await lab.SourceAsync();

        // 3680 W pendant 60 s, marge de 10 % : 67,47 Wh au plus ; continuité jusqu'à 125 s inclus.
        await lab.RecordAsync(source, T0, 12_000);
        await lab.RecordAsync(source, T0.AddSeconds(60), 12_067);
        await lab.RecordAsync(source, T0.AddSeconds(120), 12_135);
        await lab.RecordAsync(source, T0.AddSeconds(245), 12_145);
        await lab.RecordAsync(source, T0.AddSeconds(371), 12_155);

        var intervals = await lab.IntervalsAsync(source);
        Assert.Equal([IntervalQuality.Valid, IntervalQuality.Implausible, IntervalQuality.Valid, IntervalQuality.Valid], intervals.Select(i => i.Quality));
        Assert.Equal([true, true, true, false], intervals.Select(i => i.IsContinuous));
        Assert.Single(await lab.EpochsAsync(source));
        Assert.Equal(0.087m, (await lab.QueryAsync(db => db.DaysAsync(source, 1, T0.AddSeconds(400), Ct))).Total.Kwh);

        // Le filtre ne peut pas être désactivé : une source active a toujours sa puissance maximale (ARB-R35).
        var refused = await Assert.ThrowsAsync<PostgresException>(() =>
            lab.QueryAsync(db => db.EnergySources.ExecuteUpdateAsync(s => s.SetProperty(x => x.MaxPowerW, (decimal?)null), Ct)));
        Assert.Equal("ck_energy_source_enabled", refused.ConstraintName);
    }

    [Fact]
    public async Task Midnight_is_split_only_without_gap_in_the_instance_time_zone()
    {
        var lab = await LabAsync("energy_midnight", "Asia/Tokyo");
        var source = await lab.SourceAsync();
        static DateTimeOffset Tokyo(int day, int hour, int minute, int second = 0) => new(2026, 12, day, hour, minute, second, TimeSpan.FromHours(9));

        // Minuit de Tokyo sans trou, puis un trou dans la journée, puis minuit avec collecte manquée.
        await lab.RecordAsync(source, Tokyo(2, 23, 59, 30), 12_000);
        await lab.RecordAsync(source, Tokyo(3, 0, 0, 30), 12_060);
        await lab.RecordAsync(source, Tokyo(3, 23, 55), 12_100);
        await lab.RecordAsync(source, Tokyo(4, 0, 5), 12_160);

        var days = await lab.QueryAsync(db => db.DaysAsync(source, 3, Tokyo(4, 0, 6), Ct));
        Assert.Equal([new DateOnly(2026, 12, 2), new DateOnly(2026, 12, 3), new DateOnly(2026, 12, 4)], days.Days.Select(d => d.Date));
        Assert.Equal<decimal?>([0.030m, 0.070m, null], days.Days.Select(d => d.Energy.Kwh));
        Assert.Equal([true, true, false], days.Days.Select(d => d.Energy.HasEstimate));
        Assert.All(days.Days, d => Assert.False(d.Energy.Complete));
        Assert.Equal(new EnergyTotal(0.160m, 0, false, false), days.Total);
    }

    [Fact]
    public async Task Simulated_and_real_histories_never_mix()
    {
        var lab = await LabAsync("energy_sources");
        var simulated = await lab.SourceAsync(EnergySourceKind.Simulated);
        await lab.RecordAsync(simulated, T0, 500);
        await lab.RecordAsync(simulated, T0.AddMinutes(1), 520);

        var real = await lab.SourceAsync();
        var first = await lab.RecordAsync(real, T0.AddMinutes(2), 12_000);

        Assert.Null(await lab.RecordAsync(simulated, T0.AddMinutes(2), 540));
        var epoch = Assert.Single(await lab.EpochsAsync(real));
        Assert.Equal((EpochReason.FirstReference, epoch.Id), (epoch.Reason, first!.EpochId!.Value));
        Assert.Empty(await lab.IntervalsAsync(real));
        Assert.Null((await lab.QueryAsync(db => db.DaysAsync(real, 7, T0.AddMinutes(3), Ct))).Total.Kwh);
        Assert.Equal(0.020m, (await lab.QueryAsync(db => db.DaysAsync(simulated, 7, T0.AddMinutes(3), Ct))).Total.Kwh);
    }

    [Fact]
    public async Task Concurrent_readings_of_a_source_are_recorded_one_at_a_time()
    {
        var lab = await LabAsync("energy_concurrent");
        var source = await lab.SourceAsync();

        await Task.WhenAll(Enumerable.Range(0, 4).Select(k => lab.RecordAsync(source, T0.AddSeconds(60 * k), 12_000 + k)));

        var stored = await lab.QueryAsync(db => db.EnergyReadings.CountAsync(Ct));
        Assert.Single(await lab.EpochsAsync(source));
        Assert.Equal(stored - 1, (await lab.IntervalsAsync(source)).Count);
    }

    [Fact]
    public async Task Purge_waits_for_a_reading_being_recorded()
    {
        var lab = await LabAsync("energy_purge_race");
        var source = await lab.SourceAsync();
        await lab.RecordAsync(source, T0.AddDays(-40), 12_000);
        var reference = (await lab.RecordAsync(source, T0.AddDays(-40).AddMinutes(1), 12_060))!;
        var reading = new EnergyReading
        {
            Id = Guid.CreateVersion7(), SourceId = source, EpochId = reference.EpochId, ObservedAt = T0, PowerW = 50, TotalWh = 12_100,
            Quality = ReadingQuality.Valid,
        };

        // Ingestion en cours (comme RecordAsync) : source verrouillée, référence lue, relevé et intervalle pas encore écrits.
        await using (var db = lab.Db())
        await using (var tx = await db.Database.BeginTransactionAsync(Ct))
        {
            await db.Database.ExecuteSqlInterpolatedAsync($"SELECT 1 FROM energy_source WHERE id = {source} FOR UPDATE", Ct);
            var purge = lab.QueryAsync(other => other.PurgeAsync(T0, Ct));
            await Task.Delay(500, Ct);
            Assert.False(purge.IsCompleted);

            db.EnergyReadings.Add(reading);
            db.EnergyIntervals.Add(new EnergyInterval
            {
                Id = Guid.CreateVersion7(), SourceId = source, EpochId = reference.EpochId!.Value, StartReadingId = reference.Id, EndReadingId = reading.Id,
                StartAt = reference.ObservedAt, EndAt = reading.ObservedAt, DeltaWh = 40,
            });
            await db.SaveChangesAsync(Ct);
            await tx.CommitAsync(Ct);
            await purge;
        }

        Assert.Equal([reference.Id, reading.Id], await lab.QueryAsync(db => db.EnergyReadings.OrderBy(r => r.ObservedAt).Select(r => r.Id).ToListAsync(Ct)));
        Assert.Single(await lab.IntervalsAsync(source));
        Assert.Single(await lab.EpochsAsync(source));
    }

    [Fact]
    public async Task Resumption_after_purge_opens_a_new_reference()
    {
        var lab = await LabAsync("energy_resumption");
        var source = await lab.SourceAsync();
        await lab.RecordAsync(source, T0.AddDays(-40), 12_000);
        await lab.RecordAsync(source, T0.AddDays(-40).AddMinutes(1), 12_060);

        await lab.QueryAsync(db => db.PurgeAsync(T0, Ct));
        await lab.RecordAsync(source, T0, 12_100);

        var epoch = Assert.Single(await lab.EpochsAsync(source));
        Assert.Equal((EpochReason.FirstReference, T0), (epoch.Reason, epoch.StartedAt));
        Assert.Empty(await lab.IntervalsAsync(source));
        Assert.Equal(1, await lab.QueryAsync(db => db.EnergyReadings.CountAsync(Ct)));
    }
}
