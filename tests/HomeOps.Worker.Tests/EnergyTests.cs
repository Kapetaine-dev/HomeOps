using System.Net;
using System.Text;
using HomeOps.Data;
using HomeOps.Data.Energy;
using HomeOps.Data.Monitoring;
using HomeOps.Data.Tests;
using HomeOps.Pm1Simulator;
using HomeOps.Worker.Energy;
using HomeOps.Worker.Probes;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;

namespace HomeOps.Worker.Tests;

/// <summary>
/// REC21 et REC22 sur le simulateur PM1 (recette « simulé », sans prise réelle) : lecture par deux GET seulement avec Digest
/// SHA-256, jamais de Basic ni de commande ; échecs codés ; collecte, baisse du compteur et autre prise ; test demandé par le
/// Web ; mot de passe lu avec le trousseau du Web.
/// </summary>
public sealed class EnergyTests(PostgresFixture pg) : IClassFixture<PostgresFixture>
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;
    private const string Secret = "s3cret-prise";
    private static readonly IDataProtectionProvider Keys = new EphemeralDataProtectionProvider();
    private static readonly PlugPassword Password = new(Keys);

    private static byte[] Protect(string password, IDataProtectionProvider? keys = null) =>
        (keys ?? Keys).CreateProtector(EnergySettings.CredentialPurpose).Protect(Encoding.UTF8.GetBytes(password));

    /// <summary>Prise simulée sur un port local libre, protégée par mot de passe ; compteur figé à 12 000 Wh.</summary>
    private sealed class Plug : IAsyncDisposable
    {
        private WebApplication app = null!;
        public Pm1Device Device { get; } = new() { Password = Secret, Power = 0 };
        public int Port { get; private set; }

        public static async Task<Plug> StartAsync()
        {
            var plug = new Plug();
            plug.app = Pm1Simulator.Pm1Simulator.Create(plug.Device, "http://127.0.0.1:0");
            await plug.app.StartAsync(Ct);
            plug.Port = new Uri(plug.app.Urls.Single()).Port;
            return plug;
        }

        public ShellyClient Client(TargetResolver? resolve = null) =>
            new(resolve ?? LocalServer.Loopback, TimeProvider.System, NullLogger<ShellyClient>.Instance) { Port = Port };

        public Task<ShellyReading> ReadAsync(string? password = Secret, string? expected = null) =>
            Client().ReadAsync("127.0.0.1", password, expected, Ct);

        public async ValueTask DisposeAsync() => await app.DisposeAsync();
    }

    [Fact]
    public async Task A_protected_plug_is_read_with_digest_through_two_gets_only()
    {
        await using var plug = await Plug.StartAsync();
        plug.Device.Power = 42.5;

        var reading = await plug.ReadAsync();

        Assert.Equal((plug.Device.Identity, 42.5, (string?)null), (reading.Identity, reading.Sample.PowerW, reading.Sample.ErrorCode));
        Assert.InRange(reading.Sample.TotalWh!.Value, 12_000, 12_000.1);
        Assert.Equal([
            new("GET", "/rpc/Shelly.GetDeviceInfo", null), new("GET", "/rpc/Shelly.GetDeviceInfo", "Digest"),
            new("GET", "/rpc/PM1.GetStatus?id=0", null), new("GET", "/rpc/PM1.GetStatus?id=0", "Digest"),
        ], plug.Device.Requests.ToArray<Pm1Request>());
    }

    [Fact]
    public async Task A_plug_without_password_is_read_without_authentication()
    {
        await using var plug = await Plug.StartAsync();
        plug.Device.Password = null;

        var reading = await plug.ReadAsync(password: null);

        Assert.Equal((plug.Device.Identity, 0d, 12_000d), (reading.Identity, reading.Sample.PowerW, reading.Sample.TotalWh));
        Assert.All(plug.Device.Requests, r => Assert.Null(r.Authorization));
    }

    [Fact]
    public async Task Authentication_failures_are_coded_and_the_password_never_sent_in_clear()
    {
        await using var plug = await Plug.StartAsync();

        Assert.Equal(EnergyErrors.AuthRequired, (await plug.ReadAsync(password: null)).Sample.ErrorCode);
        Assert.Equal(EnergyErrors.AuthFailed, (await plug.ReadAsync("mauvais")).Sample.ErrorCode);
        plug.Device.Mode = Pm1Mode.BasicOnly;
        var basic = await plug.ReadAsync();

        Assert.Equal((null, EnergyErrors.AuthUnsupported), (basic.Identity, basic.Sample.ErrorCode));
        Assert.DoesNotContain(plug.Device.Requests, r => r.Authorization is not (null or "Digest"));
        Assert.All(plug.Device.Requests, r => Assert.Equal("GET", r.Method));
    }

    [Theory]
    [InlineData(Pm1Mode.Http500, ProbeErrors.HttpStatus)]
    [InlineData(Pm1Mode.CounterError, EnergyErrors.DeviceError)]
    [InlineData(Pm1Mode.LargeBody, EnergyErrors.BodyTooLarge)]
    [InlineData(Pm1Mode.ChunkedBody, EnergyErrors.BodyTooLarge)]
    [InlineData(Pm1Mode.MissingFields, Readings.Incomplete)]
    [InlineData(Pm1Mode.WrongTypes, Readings.Incomplete)]
    [InlineData(Pm1Mode.DuplicateKeys, EnergyErrors.JsonInvalid)]
    public async Task Faulty_answers_never_give_a_valid_reading(Pm1Mode mode, string code)
    {
        await using var plug = await Plug.StartAsync();
        plug.Device.Mode = mode;

        var reading = await plug.ReadAsync();

        var classified = Readings.Classify(reading.Sample);
        Assert.NotEqual(ReadingQuality.Valid, classified.Quality);
        Assert.Equal(code, classified.ErrorCode);
        Assert.Null(classified.TotalWh);
    }

    [Fact]
    public async Task A_sha256_challenge_is_chosen_among_several()
    {
        await using var plug = await Plug.StartAsync();
        plug.Device.Mode = Pm1Mode.Md5First;

        var reading = await plug.ReadAsync();

        Assert.Equal((plug.Device.Identity, (string?)null), (reading.Identity, reading.Sample.ErrorCode));
    }

    /// <summary>Le Digest, attaquable hors ligne, ne part que vers la prise attendue ; une autre ne reçoit pas PM1.GetStatus.</summary>
    [Theory]
    [InlineData("other", Secret)]
    [InlineData("foreign-realm", Secret)]
    [InlineData("other", null)]
    public async Task Another_plug_never_receives_the_password_nor_the_status_request(string scenario, string? password)
    {
        await using var plug = await Plug.StartAsync();
        var expected = plug.Device.Identity;
        plug.Device.Password = password;
        if (scenario == "other")
            plug.Device.Identity = "shellypmminig3-000000000001";
        else
            plug.Device.Mode = Pm1Mode.ForeignRealm;

        var reading = await plug.ReadAsync(password, expected);

        Assert.Equal(EnergyErrors.IdentityChanged, reading.Sample.ErrorCode);
        Assert.All(plug.Device.Requests, r => Assert.Equal((null, "/rpc/Shelly.GetDeviceInfo"), (r.Authorization, r.Path)));
    }

    [Fact]
    public async Task A_tested_plug_whose_realm_is_not_its_identity_never_receives_the_status_digest()
    {
        await using var plug = await Plug.StartAsync();
        plug.Device.Mode = Pm1Mode.ForeignRealm;

        var reading = await plug.ReadAsync();

        Assert.Equal(EnergyErrors.AuthUnsupported, reading.Sample.ErrorCode);
        Assert.DoesNotContain(plug.Device.Requests, r => r.Path.StartsWith("/rpc/PM1.GetStatus") && r.Authorization is not null);
    }

    [Fact]
    public async Task A_silent_plug_times_out_after_five_seconds()
    {
        await using var plug = await Plug.StartAsync();
        plug.Device.Mode = Pm1Mode.Silence;
        var started = TimeProvider.System.GetTimestamp();

        var reading = await plug.ReadAsync();

        Assert.Equal(ProbeErrors.Timeout, reading.Sample.ErrorCode);
        Assert.InRange(TimeProvider.System.GetElapsedTime(started), Sources.Timeout, Sources.Timeout + TimeSpan.FromSeconds(2));
    }

    [Fact]
    public async Task An_address_refused_by_the_network_policy_is_never_contacted()
    {
        await using var plug = await Plug.StartAsync();
        TargetResolver refuse = (_, _) => Task.FromResult<(IPAddress[], TargetError?)>(([], new(ProbeErrors.AddressNotAllowed, "refusée")));

        var refused = await plug.Client(refuse).ReadAsync("127.0.0.1", Secret, null, Ct);
        var listener = new System.Net.Sockets.TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var port = ((IPEndPoint)listener.LocalEndpoint).Port;
        listener.Stop(); // port libre, plus rien n'y écoute
        var closed = await new ShellyClient(LocalServer.Loopback, TimeProvider.System, NullLogger<ShellyClient>.Instance) { Port = port }
            .ReadAsync("127.0.0.1", Secret, null, Ct);

        Assert.Equal(ProbeErrors.AddressNotAllowed, refused.Sample.ErrorCode);
        Assert.Empty(plug.Device.Requests);
        Assert.Equal(ProbeErrors.ConnectionRefused, closed.Sample.ErrorCode);
    }

    private async Task<(string Database, Guid SourceId)> SourceAsync(string name, byte[]? credential, EnergySourceKind kind = EnergySourceKind.Real)
    {
        var database = await pg.CreateDatabaseAsync(name);
        await PostgresFixture.MigrateAsync(database);
        await using var db = PostgresFixture.Context(database);
        var source = new EnergySource
        {
            Id = Guid.CreateVersion7(), DeviceIdentity = new Pm1Device().Identity, Kind = kind, Enabled = true, ConfiguredAt = DateTimeOffset.UtcNow,
            Address = "127.0.0.1", CredentialProtected = credential, MaxPowerW = 3680,
        };
        db.AddRange(new InstanceSettings { Timezone = "Europe/Paris" }, source);
        await db.SaveChangesAsync(Ct);
        return (database, source.Id);
    }

    private static EnergyCollector Collector(Plug plug, EnergySourceKind kind = EnergySourceKind.Real) => new(DockerTests.NoScopes, plug.Client(),
        Password, new EnergySettings(kind), TimeProvider.System, NullLogger<EnergyCollector>.Instance);

    [Fact]
    public async Task The_collector_records_readings_a_counter_drop_and_another_plug_apart()
    {
        await using var plug = await Plug.StartAsync();
        var (database, source) = await SourceAsync("energy_collector", Protect(Secret));
        await using var db = PostgresFixture.Context(database);
        var collector = Collector(plug);

        await collector.RunAsync(db, Ct);
        plug.Device.Total = 12_060;
        await collector.RunAsync(db, Ct);
        plug.Device.Total = 5; // compteur remis à zéro
        await collector.RunAsync(db, Ct);
        plug.Device.Identity = "shellypmminig3-000000000001"; // autre prise à la même adresse
        var before = plug.Device.Requests.Count;
        await collector.RunAsync(db, Ct);
        Assert.All(plug.Device.Requests.Skip(before), r => Assert.Equal((null, "/rpc/Shelly.GetDeviceInfo"), (r.Authorization, r.Path)));

        var readings = await db.EnergyReadings.AsNoTracking().OrderBy(r => r.ObservedAt).ToListAsync(Ct);
        Assert.Equal([(ReadingQuality.Valid, 12_000m, null), (ReadingQuality.Valid, 12_060m, null), (ReadingQuality.Valid, 5m, null),
            (ReadingQuality.Error, null, EnergyErrors.IdentityChanged)], readings.Select(r => (r.Quality, r.TotalWh, r.ErrorCode)));
        Assert.All(readings, r => Assert.Equal(source, r.SourceId));
        Assert.Equal([EpochReason.FirstReference, EpochReason.CounterReset],
            await db.EnergyEpochs.OrderBy(e => e.StartedAt).Select(e => e.Reason).ToListAsync(Ct));
        Assert.Equal(60m, await db.EnergyIntervals.Select(i => i.DeltaWh).SingleAsync(Ct));
    }

    [Fact]
    public async Task An_unreadable_password_is_recorded_and_a_source_of_the_other_mode_is_not_read()
    {
        await using var plug = await Plug.StartAsync();
        var (database, _) = await SourceAsync("energy_collector_keys", Protect(Secret, new EphemeralDataProtectionProvider()));
        await using var db = PostgresFixture.Context(database);

        await Collector(plug, EnergySourceKind.Simulated).RunAsync(db, Ct);
        Assert.False(await db.EnergyReadings.AnyAsync(Ct));
        await Collector(plug).RunAsync(db, Ct);

        Assert.Equal(EnergyErrors.CredentialUnreadable, await db.EnergyReadings.Select(r => r.ErrorCode).SingleAsync(Ct));
        Assert.Empty(plug.Device.Requests);
    }

    [Fact]
    public async Task A_test_requested_by_the_web_is_answered_and_its_password_erased()
    {
        await using var plug = await Plug.StartAsync();
        plug.Device.Power = 12.5;
        var database = await pg.CreateDatabaseAsync("energy_checker");
        await PostgresFixture.MigrateAsync(database);
        await using var db = PostgresFixture.Context(database);
        EnergyCheck Check(string password, TimeSpan age) => new()
        {
            Id = Guid.CreateVersion7(), Address = "127.0.0.1", CredentialProtected = Protect(password), RequestedAt = DateTimeOffset.UtcNow - age,
        };
        var (good, wrong, stale) = (Check(Secret, TimeSpan.Zero), Check("mauvais", TimeSpan.Zero), Check(Secret, TimeSpan.FromSeconds(9)));
        db.EnergyChecks.AddRange(good, wrong, stale);
        await db.SaveChangesAsync(Ct);

        await new EnergyChecker(DockerTests.NoScopes, plug.Client(), Password, TimeProvider.System, NullLogger<EnergyChecker>.Instance).RunAsync(db, Ct);

        var checks = await db.EnergyChecks.AsNoTracking().ToDictionaryAsync(c => c.Id, Ct);
        Assert.Equal((EnergyCheckState.Done, plug.Device.Identity, 12.5m, (string?)null),
            (checks[good.Id].State, checks[good.Id].DeviceIdentity, checks[good.Id].PowerW, checks[good.Id].ResultCode));
        Assert.Equal((EnergyCheckState.Failed, EnergyErrors.AuthFailed), (checks[wrong.Id].State, checks[wrong.Id].ResultCode));
        Assert.Equal((EnergyCheckState.Failed, EnergyErrors.Expired), (checks[stale.Id].State, checks[stale.Id].ResultCode));
        Assert.All(checks.Values, c => Assert.Null(c.CredentialProtected));
        Assert.Equal(6, plug.Device.Requests.Count); // la demande périmée n'appelle pas la prise
        Assert.False(await db.EnergyReadings.AnyAsync(Ct));
    }

    [Fact]
    public async Task A_late_answer_never_reopens_a_test_the_web_closed()
    {
        await using var plug = await Plug.StartAsync();
        plug.Device.Mode = Pm1Mode.Silence;
        var database = await pg.CreateDatabaseAsync("energy_checker_late");
        await PostgresFixture.MigrateAsync(database);
        await using var db = PostgresFixture.Context(database);
        var check = new EnergyCheck { Id = Guid.CreateVersion7(), Address = "127.0.0.1", CredentialProtected = Protect(Secret), RequestedAt = DateTimeOffset.UtcNow };
        db.EnergyChecks.Add(check);
        await db.SaveChangesAsync(Ct);

        var run = new EnergyChecker(DockerTests.NoScopes, plug.Client(), Password, TimeProvider.System, NullLogger<EnergyChecker>.Instance).RunAsync(db, Ct);
        while (plug.Device.Requests.IsEmpty)
            await Task.Delay(50, Ct);
        await using (var web = PostgresFixture.Context(database))
            await web.EnergyChecks.Where(c => c.Id == check.Id).ExpireAsync(Ct); // le Web n'attend plus
        await run; // la prise muette répond TIMEOUT, trop tard

        var closed = await db.EnergyChecks.AsNoTracking().SingleAsync(Ct);
        Assert.Equal((EnergyCheckState.Failed, EnergyErrors.Expired, (byte[]?)null), (closed.State, closed.ResultCode, closed.CredentialProtected));
    }

    [Fact]
    public void The_worker_reads_the_password_with_the_web_key_ring_and_never_creates_a_key()
    {
        var keys = Directory.CreateTempSubdirectory("homeops-keys-");
        var empty = Directory.CreateTempSubdirectory("homeops-keys-");
        var web = DataProtectionProvider.Create(keys, b => b.SetApplicationName("HomeOps"));
        static PlugPassword Worker(DirectoryInfo directory)
        {
            var services = new ServiceCollection();
            services.AddDataProtection().SetApplicationName("HomeOps").PersistKeysToFileSystem(directory).DisableAutomaticKeyGeneration();
            return new PlugPassword(services.BuildServiceProvider().GetRequiredService<IDataProtectionProvider>());
        }

        Assert.True(Worker(keys).TryReveal(Protect(Secret, web), out var password));
        Assert.Equal(Secret, password);
        Assert.False(Worker(empty).TryReveal(Protect(Secret, web), out _));
        Assert.Empty(empty.GetFiles());
        Assert.True(Worker(empty).TryReveal(null, out var none));
        Assert.Null(none);
    }

    [Theory]
    [InlineData(null, null, EnergySourceKind.Real)]
    [InlineData("false", "lab", EnergySourceKind.Real)]
    [InlineData(" true ", "lab", EnergySourceKind.Simulated)]
    [InlineData("true", "production", null)]
    [InlineData("true", null, null)]
    [InlineData("oui", "lab", null)]
    public void Simulation_is_fixed_by_the_deployment_and_refused_outside_the_lab(string? simulated, string? environment, EnergySourceKind? expected)
    {
        var configuration = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["HomeOps:Energy:Simulated"] = simulated, ["HomeOps:Environment"] = environment,
        }).Build();

        if (expected is { } kind)
            Assert.Equal(kind, EnergySettings.From(configuration).Kind);
        else
            Assert.Throws<FormatException>(() => EnergySettings.From(configuration));
    }
}
