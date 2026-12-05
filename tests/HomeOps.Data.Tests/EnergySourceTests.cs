using HomeOps.Data.Energy;
using Microsoft.EntityFrameworkCore;

namespace HomeOps.Data.Tests;

/// <summary>ENE-01 et REC26 : adresse, enregistrement de la source et test de la prise.</summary>
public sealed class EnergySourceTests(PostgresFixture pg) : IClassFixture<PostgresFixture>
{
    private static readonly DateTimeOffset T0 = new(2026, 12, 5, 10, 0, 0, TimeSpan.Zero);
    private static CancellationToken Ct => TestContext.Current.CancellationToken;
    private const string Plug = "shellypmminig3-84fce63957f0", Other = "shellypmminig3-000000000001";
    private static readonly byte[] Secret = [1, 2, 3];

    private static SourceSettings On(string address = "192.168.1.50", decimal max = 3680) => new(true, address, Secret, 0.25m, max);
    /// <summary>Désactivation depuis le formulaire affiché, qui reprend la configuration enregistrée.</summary>
    private static readonly SourceSettings Off = new(false, "192.168.1.50", Secret, 0.25m, 3680);

    private async Task<string> DatabaseAsync(string name)
    {
        var database = await pg.CreateDatabaseAsync(name);
        await PostgresFixture.MigrateAsync(database);
        await using var db = PostgresFixture.Context(database);
        db.InstanceSettings.Add(new InstanceSettings { Timezone = "Europe/Paris" });
        await db.SaveChangesAsync(Ct);
        return database;
    }

    private static async Task<SourceChange> SaveAsync(string database, SourceSettings settings, string? identity = Plug,
        EnergySourceKind kind = EnergySourceKind.Real, long? revision = null, DateTimeOffset? at = null)
    {
        await using var db = PostgresFixture.Context(database);
        revision ??= (await db.LatestAsync(Ct)).Revision();
        return await db.SaveSourceAsync(settings, identity, kind, revision.Value, new FixedClock(at ?? T0), "test", Ct);
    }

    private static async Task<List<EnergySource>> SourcesAsync(string database)
    {
        await using var db = PostgresFixture.Context(database);
        return await db.EnergySources.AsNoTracking().OrderBy(s => s.Id).ToListAsync(Ct);
    }

    [Theory]
    [InlineData(" 192.168.1.50 ", "192.168.1.50")]
    [InlineData("shelly-salon.lan", "shelly-salon.lan")]
    [InlineData("[fd00::50]", "fd00::50")]
    [InlineData("http://192.168.1.50", null)]
    [InlineData("192.168.1.50:80", null)]
    [InlineData("shelly/rpc", null)]
    [InlineData("", null)]
    [InlineData(null, null)]
    public void Address_is_a_bare_host_name_or_ip(string? input, string? expected) => Assert.Equal(expected, Sources.ParseAddress(input));

    [Fact]
    public void Address_longer_than_a_dns_name_is_refused() =>
        Assert.Null(Sources.ParseAddress(string.Join('.', Enumerable.Repeat(new string('a', 63), 4)))); // 255 caractères

    [Fact]
    public async Task Saving_creates_then_updates_the_source_of_the_plug_with_an_audit_trail()
    {
        var database = await DatabaseAsync("energy_source_save");

        Assert.Equal(SourceChange.Created, await SaveAsync(database, On()));
        Assert.Equal(SourceChange.Saved, await SaveAsync(database, On("shelly.lan", 2000), at: T0.AddMinutes(1)));

        var source = Assert.Single(await SourcesAsync(database));
        Assert.Equal((Plug, EnergySourceKind.Real, true, "shelly.lan", 0.25m, 2000m, T0.AddMinutes(1)),
            (source.DeviceIdentity, source.Kind, source.Enabled, source.Address, source.TariffEurPerKwh, source.MaxPowerW, source.ConfiguredAt));
        Assert.Equal(Secret, source.CredentialProtected);
        await using var db = PostgresFixture.Context(database);
        Assert.Equal([source.Id, source.Id], await db.AuditEvents.Where(e => e.Action == "settings.energy" && e.Outcome == AuditOutcome.Success)
            .Select(e => e.TargetId!.Value).ToListAsync(Ct));
    }

    [Fact]
    public async Task Another_plug_or_mode_opens_a_new_source_and_keeps_the_previous_history()
    {
        var database = await DatabaseAsync("energy_source_identity");
        await SaveAsync(database, On());
        var first = Assert.Single(await SourcesAsync(database));
        await using (var db = PostgresFixture.Context(database))
            Assert.NotNull(await db.RecordAsync(first.Id, new EnergySample(T0, 50, 1_000, null), Ct));

        Assert.Equal(SourceChange.Created, await SaveAsync(database, On(), Other, at: T0.AddMinutes(1)));
        Assert.Equal(SourceChange.Created, await SaveAsync(database, On(), Other, EnergySourceKind.Simulated, at: T0.AddMinutes(2)));

        var sources = await SourcesAsync(database);
        Assert.Equal([(Plug, EnergySourceKind.Real, false), (Other, EnergySourceKind.Real, false), (Other, EnergySourceKind.Simulated, true)],
            sources.Select(s => (s.DeviceIdentity, s.Kind, s.Enabled)));
        await using var check = PostgresFixture.Context(database);
        Assert.Equal(first.Id, await check.EnergyReadings.Select(r => r.SourceId).SingleAsync(Ct));
    }

    [Fact]
    public async Task Disabling_stops_readings_and_enabling_the_same_plug_again_resumes_its_source()
    {
        var database = await DatabaseAsync("energy_source_disable");
        await SaveAsync(database, On());

        Assert.Equal(SourceChange.Disabled, await SaveAsync(database, Off, identity: null, at: T0.AddMinutes(1)));
        var disabled = Assert.Single(await SourcesAsync(database));
        Assert.False(disabled.Enabled);
        Assert.Equal("192.168.1.50", disabled.Address); // configuration gardée pour la réactivation
        await using (var db = PostgresFixture.Context(database))
            Assert.Null(await db.RecordAsync(disabled.Id, new EnergySample(T0.AddMinutes(2), 50, 1_000, null), Ct));
        Assert.Equal(SourceChange.Saved, await SaveAsync(database, Off, identity: null, at: T0.AddMinutes(3))); // rien d'actif

        Assert.Equal(SourceChange.Saved, await SaveAsync(database, On(), at: T0.AddMinutes(4)));
        var resumed = Assert.Single(await SourcesAsync(database));
        Assert.Equal((disabled.Id, true), (resumed.Id, resumed.Enabled));
    }

    [Fact]
    public async Task Disabling_applies_the_form_and_can_remove_the_password()
    {
        var database = await DatabaseAsync("energy_source_disable_form");
        await SaveAsync(database, On());

        Assert.Equal(SourceChange.Disabled, await SaveAsync(database, Off with { Credential = null, TariffEurPerKwh = 0.3m, MaxPowerW = null },
            identity: null, at: T0.AddMinutes(1)));

        var source = Assert.Single(await SourcesAsync(database));
        Assert.Equal((false, "192.168.1.50", null, 0.3m, null), (source.Enabled, source.Address, source.CredentialProtected, source.TariffEurPerKwh,
            source.MaxPowerW));
    }

    [Fact]
    public async Task Enabling_a_previous_plug_again_shows_it_and_keeps_it_active()
    {
        var database = await DatabaseAsync("energy_source_back");
        await SaveAsync(database, On());
        await SaveAsync(database, On("192.168.1.51"), Other, at: T0.AddMinutes(1));

        Assert.Equal(SourceChange.Saved, await SaveAsync(database, On(), at: T0.AddMinutes(2)));
        await using (var db = PostgresFixture.Context(database))
            Assert.Equal((Plug, true), await db.LatestAsync(Ct) is { } shown ? (shown.DeviceIdentity, shown.Enabled) : default);

        // Le formulaire affiché, enregistré tel quel, garde la prise reprise active.
        Assert.Equal(SourceChange.Saved, await SaveAsync(database, On(), at: T0.AddMinutes(3)));
        Assert.Equal([(Plug, true), (Other, false)], (await SourcesAsync(database)).Select(s => (s.DeviceIdentity, s.Enabled)));
    }

    [Fact]
    public async Task A_configuration_changed_since_it_was_read_is_not_overwritten()
    {
        var database = await DatabaseAsync("energy_source_stale");
        Assert.Equal(SourceChange.Created, await SaveAsync(database, On(), revision: 0));

        Assert.Equal(SourceChange.Stale, await SaveAsync(database, On("shelly.lan"), revision: 0));
        Assert.Equal(SourceChange.Stale, await SaveAsync(database, Off, identity: null, revision: 0));

        Assert.Equal("192.168.1.50", Assert.Single(await SourcesAsync(database)).Address);
    }

    [Fact]
    public async Task Two_saves_from_the_same_form_keep_one_active_source()
    {
        var database = await DatabaseAsync("energy_source_race");

        var changes = await Task.WhenAll(SaveAsync(database, On(), revision: 0), SaveAsync(database, On(), Other, revision: 0));

        Assert.Equal([SourceChange.Stale, SourceChange.Created], changes.Order());
        Assert.Single(await SourcesAsync(database));
    }

    [Fact]
    public Task An_enabled_source_requires_the_identity_read_on_the_plug() =>
        Assert.ThrowsAsync<ArgumentNullException>(() => SaveAsync("Host=localhost;Database=unused", On(), identity: null, revision: 0));

    [Fact]
    public async Task A_test_returns_the_answer_of_the_worker_without_touching_the_history()
    {
        var database = await DatabaseAsync("energy_check_answer");
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(Ct);
        var worker = Task.Run(async () =>
        {
            await using var db = PostgresFixture.Context(database);
            while (await db.EnergyChecks.Where(c => c.State == EnergyCheckState.Pending).ExecuteUpdateAsync(u => u
                .SetProperty(c => c.State, EnergyCheckState.Done).SetProperty(c => c.DeviceIdentity, Plug)
                .SetProperty(c => c.PowerW, 12.5m).SetProperty(c => c.CredentialProtected, (byte[]?)null), stop.Token) == 0)
                await Task.Delay(50, stop.Token);
        }, Ct);

        await using var web = PostgresFixture.Context(database);
        var check = await web.CheckAsync("192.168.1.50", Secret, TimeProvider.System, Ct);
        await worker;

        Assert.Equal((EnergyCheckState.Done, Plug, 12.5m, (byte[]?)null), (check.State, check.DeviceIdentity, check.PowerW, check.CredentialProtected));
        Assert.False(await web.EnergySources.AnyAsync(Ct));
        Assert.False(await web.EnergyReadings.AnyAsync(Ct));
    }

    [Fact]
    public async Task An_unanswered_test_is_closed_and_its_password_erased()
    {
        var database = await DatabaseAsync("energy_check_expired");
        await using var db = PostgresFixture.Context(database);
        db.EnergyChecks.Add(new EnergyCheck { Id = Guid.NewGuid(), Address = "192.168.1.50", CredentialProtected = Secret, RequestedAt = T0 });
        await db.SaveChangesAsync(Ct);

        Assert.Equal(1, await db.EnergyChecks.Where(c => c.State == EnergyCheckState.Pending).ExpireAsync(Ct));

        var check = await db.EnergyChecks.AsNoTracking().SingleAsync(Ct);
        Assert.Equal((EnergyCheckState.Failed, EnergyErrors.Expired, (byte[]?)null), (check.State, check.ResultCode, check.CredentialProtected));
    }

    private sealed class FixedClock(DateTimeOffset now) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => now;
    }
}
