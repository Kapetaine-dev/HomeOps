using System.Net;
using HomeOps.Data;
using HomeOps.Data.Monitoring;
using HomeOps.Data.Tests;
using HomeOps.Worker.Probes;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;

namespace HomeOps.Worker.Tests;

/// <summary>REC10 et REC11 : ordonnancement, contrôles immédiats, reprise sans rafale et erreur interne.</summary>
public sealed class ProbeSchedulerTests(PostgresFixture pg) : IClassFixture<PostgresFixture>
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private sealed class Lab(string connectionString, ServiceProvider services) : IAsyncDisposable
    {
        public HomeOpsDbContext Db() => PostgresFixture.Context(connectionString);

        public ProbeScheduler Scheduler(TargetResolver resolve, TimeProvider? clock = null) => new(
            services.GetRequiredService<IServiceScopeFactory>(), new ProbeRunner(resolve, TimeProvider.System), clock ?? TimeProvider.System,
            NullLogger<ProbeScheduler>.Instance);

        /// <summary>Service et sondes HTTP vers le port donné, dues à l'instant indiqué.</summary>
        public async Task<(Guid Service, Guid[] Probes)> SeedAsync(int count, int port, DateTimeOffset? due, ServiceMode mode = ServiceMode.Normal)
        {
            await using var db = Db();
            var service = new Service { Id = Guid.CreateVersion7(), Name = "Nextcloud", NormalizedName = "NEXTCLOUD", Address = "nas.lan", Mode = mode };
            db.Services.Add(service);
            var probes = Enumerable.Range(1, count).Select(i => new Probe
            {
                Id = Guid.CreateVersion7(), ServiceId = service.Id, Name = $"Sonde {i}", Type = ProbeType.Http, Target = $"http://localhost:{port}/",
                ExpectedStatus = 200, IntervalSeconds = 60, TimeoutSeconds = 5, FailThreshold = 3, SuccessThreshold = 2, NextDueAt = due,
            }).ToArray();
            db.Probes.AddRange(probes);
            db.ProbeStates.AddRange(probes.Select(p => new ProbeState { ProbeId = p.Id }));
            await db.SaveChangesAsync(Ct);
            return (service.Id, [.. probes.Select(p => p.Id)]);
        }

        public async ValueTask DisposeAsync() => await services.DisposeAsync();
    }

    private async Task<Lab> LabAsync()
    {
        var connectionString = await pg.CreateDatabaseAsync("w" + Guid.NewGuid().ToString("N"));
        await PostgresFixture.MigrateAsync(connectionString);
        var configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?> { ["ConnectionStrings:HomeOps"] = connectionString }).Build();
        return new Lab(connectionString, new ServiceCollection().AddSingleton<IConfiguration>(configuration).AddHomeOpsDb().BuildServiceProvider());
    }

    [Fact]
    public async Task Five_checks_run_at_most_in_parallel_and_never_twice_for_a_probe()
    {
        await using var lab = await LabAsync();
        await using var server = new LocalServer(LocalServer.Http("200 OK", delay: TimeSpan.FromSeconds(1)));
        var (_, probes) = await lab.SeedAsync(7, server.Port, DateTimeOffset.UtcNow.AddSeconds(-1));
        var scheduler = lab.Scheduler(LocalServer.Loopback);

        await scheduler.DispatchAsync(Ct);
        await scheduler.DispatchAsync(Ct); // places toutes prises : rien de plus, aucune sonde relancée
        await scheduler.IdleAsync();

        await using var db = lab.Db();
        Assert.Equal(5, await db.ProbeResults.CountAsync(Ct));
        Assert.Equal(5, await db.ProbeResults.Select(r => r.ProbeId).Distinct().CountAsync(Ct));
        Assert.Equal(5, server.MaxActive);

        await scheduler.DispatchAsync(Ct);
        await scheduler.IdleAsync();
        Assert.Equal(probes.Order(), (await db.ProbeResults.Select(r => r.ProbeId).ToListAsync(Ct)).Order());
        var result = await db.ProbeResults.FirstAsync(Ct);
        Assert.Equal((ProbeOutcome.Pass, (short?)200, 1, 0), (result.Outcome, result.HttpStatus, result.ProbeRevision, result.ModeRevision));
        Assert.InRange(result.DurationMs, 900, 5_000);
        var next = await db.Probes.Where(p => p.Id == result.ProbeId).Select(p => p.NextDueAt).SingleAsync(Ct);
        Assert.Equal(result.ObservedAt.AddSeconds(60), next);
    }

    [Fact]
    public async Task An_immediate_check_runs_once_and_keeps_its_result()
    {
        await using var lab = await LabAsync();
        await using var server = new LocalServer(LocalServer.Http("503 Service Unavailable"));
        var (_, probes) = await lab.SeedAsync(1, server.Port, DateTimeOffset.UtcNow.AddHours(1), ServiceMode.Suspended);
        await using var db = lab.Db();
        var request = new CheckRequest { Id = Guid.CreateVersion7(), ProbeId = probes[0], IdempotencyKey = Guid.NewGuid(), RequestedAt = DateTimeOffset.UtcNow };
        db.CheckRequests.Add(request);
        await db.SaveChangesAsync(Ct);
        var scheduler = lab.Scheduler(LocalServer.Loopback);

        await scheduler.DispatchAsync(Ct);
        await scheduler.IdleAsync();
        await scheduler.DispatchAsync(Ct);
        await scheduler.IdleAsync();

        var done = await db.CheckRequests.AsNoTracking().SingleAsync(Ct);
        var result = await db.ProbeResults.SingleAsync(Ct);
        Assert.Equal((CheckRequestState.Done, result.Id), (done.State, done.ResultId));
        Assert.Equal((ProbeOutcome.Fail, ProbeErrors.HttpStatus, (short?)503), (result.Outcome, result.ErrorCode, result.HttpStatus));
    }

    [Fact]
    public async Task A_suspended_service_has_no_periodic_check()
    {
        await using var lab = await LabAsync();
        await using var server = new LocalServer(LocalServer.Http("200 OK"));
        await lab.SeedAsync(1, server.Port, DateTimeOffset.UtcNow.AddSeconds(-1), ServiceMode.Suspended);
        var scheduler = lab.Scheduler(LocalServer.Loopback);

        await scheduler.DispatchAsync(Ct);
        await scheduler.IdleAsync();

        await using var db = lab.Db();
        Assert.False(await db.ProbeResults.AnyAsync(Ct));
        Assert.Equal(0, server.Connections);
    }

    [Fact]
    public async Task Missed_due_dates_are_spread_instead_of_replayed_after_a_restart()
    {
        await using var lab = await LabAsync();
        var now = DateTimeOffset.UtcNow;
        var (_, probes) = await lab.SeedAsync(6, 80, now.AddMinutes(-10));
        await using var db = lab.Db();
        await db.Probes.Where(p => p.Id == probes[0]).ExecuteUpdateAsync(u => u.SetProperty(p => p.NextDueAt, (DateTimeOffset?)null), Ct);
        db.CheckRequests.Add(new CheckRequest
        {
            Id = Guid.CreateVersion7(), ProbeId = probes[1], IdempotencyKey = Guid.NewGuid(), RequestedAt = now.AddMinutes(-10),
            State = CheckRequestState.Running,
        });
        await db.SaveChangesAsync(Ct);
        var scheduler = lab.Scheduler((_, _) => throw new InvalidOperationException("aucune connexion attendue"), new FixedClock(now));

        Assert.True(await scheduler.ReplanAsync(Ct));

        var due = await db.Probes.Select(p => p.NextDueAt!.Value).ToListAsync(Ct);
        Assert.All(due, d => Assert.InRange(d, now, now.AddSeconds(10)));
        Assert.True(due.Distinct().Count() > 1);
        // Juste avant la première échéance étalée, rien ne part ; la demande restée RUNNING échoue, sans rejeu.
        await lab.Scheduler((_, _) => throw new InvalidOperationException("aucune connexion attendue"), new FixedClock(now.AddSeconds(-1)))
            .DispatchAsync(Ct);
        Assert.Equal(CheckRequestState.Failed, await db.CheckRequests.Select(r => r.State).SingleAsync(Ct));
        Assert.False(await db.ProbeResults.AnyAsync(Ct));
    }

    [Fact]
    public async Task An_internal_error_is_kept_apart_from_target_failures()
    {
        await using var lab = await LabAsync();
        await lab.SeedAsync(1, 80, DateTimeOffset.UtcNow.AddSeconds(-1));
        var scheduler = lab.Scheduler((_, _) => throw new InvalidOperationException("panne interne"));

        await scheduler.DispatchAsync(Ct);
        await scheduler.IdleAsync();

        await using var db = lab.Db();
        var result = await db.ProbeResults.SingleAsync(Ct);
        Assert.Equal((ProbeOutcome.ErrorInternal, ProbeErrors.Internal), (result.Outcome, result.ErrorCode));
    }

    [Fact]
    public async Task A_result_keeps_the_revision_it_ran_with_and_a_newer_one_keeps_its_schedule()
    {
        await using var lab = await LabAsync();
        var (_, probes) = await lab.SeedAsync(1, 80, DateTimeOffset.UtcNow.AddSeconds(-1));
        var scheduler = lab.Scheduler(async (_, ct) =>
        {
            // Modification enregistrée par le Web pendant le contrôle : nouvelle révision, replanifiée.
            await using var web = lab.Db();
            await web.Probes.ExecuteUpdateAsync(u => u.SetProperty(p => p.Revision, 2).SetProperty(p => p.NextDueAt, (DateTimeOffset?)null), ct);
            return ([IPAddress.Loopback], new TargetError(ProbeErrors.ConnectionRefused, "fermé"));
        });

        await scheduler.DispatchAsync(Ct);
        await scheduler.IdleAsync();

        await using var db = lab.Db();
        Assert.Equal(1, await db.ProbeResults.Select(r => r.ProbeRevision).SingleAsync(Ct));
        Assert.Null(await db.Probes.Select(p => p.NextDueAt).SingleAsync(Ct));
    }

    [Fact]
    public async Task A_mode_change_during_a_check_keeps_the_new_schedule()
    {
        await using var lab = await LabAsync();
        var (serviceId, _) = await lab.SeedAsync(1, 80, DateTimeOffset.UtcNow.AddSeconds(-1));
        var respread = DateTimeOffset.UtcNow.AddSeconds(5);
        var scheduler = lab.Scheduler(async (_, ct) =>
        {
            // Maintenance démarrée pendant le contrôle, puis tick suivant : nouvelle échéance dans les 10 s.
            await using var web = lab.Db();
            await using (var tx = await web.Database.BeginTransactionAsync(ct))
            {
                var service = (await web.LockServiceAsync(serviceId, ct))!;
                await web.ChangeAsync(service, ServiceMode.Maintenance, DateTimeOffset.UtcNow, ct, DateTimeOffset.UtcNow.AddHours(1));
                await web.SaveChangesAsync(ct);
                await tx.CommitAsync(ct);
            }
            await web.Probes.ExecuteUpdateAsync(u => u.SetProperty(p => p.NextDueAt, respread), ct);
            return ([IPAddress.Loopback], new TargetError(ProbeErrors.ConnectionRefused, "fermé"));
        });

        await scheduler.DispatchAsync(Ct);
        await scheduler.IdleAsync();

        await using var db = lab.Db();
        Assert.Equal(0, await db.ProbeResults.Select(r => r.ModeRevision).SingleAsync(Ct));
        Assert.Equal(respread, (await db.Probes.Select(p => p.NextDueAt).SingleAsync(Ct))!.Value, TimeSpan.FromMilliseconds(1));
    }

    [Fact]
    public async Task A_result_that_cannot_be_recorded_still_postpones_the_probe()
    {
        await using var lab = await LabAsync();
        await lab.SeedAsync(1, 80, DateTimeOffset.UtcNow.AddSeconds(-1));
        var scheduler = lab.Scheduler(async (_, ct) =>
        {
            // Enregistrement voué à l'échec (contrainte violée), comme une panne durable de la base.
            await using var db = lab.Db();
            await db.Database.ExecuteSqlRawAsync("ALTER TABLE probe_result ADD CONSTRAINT ck_test_refus CHECK (false) NOT VALID", ct);
            return ([IPAddress.Loopback], new TargetError(ProbeErrors.ConnectionRefused, "fermé"));
        });

        await scheduler.DispatchAsync(Ct);
        await scheduler.IdleAsync();

        await using var db = lab.Db();
        Assert.False(await db.ProbeResults.AnyAsync(Ct));
        Assert.True(await db.Probes.Select(p => p.NextDueAt).SingleAsync(Ct) > DateTimeOffset.UtcNow.AddSeconds(50));
    }

    private sealed class FixedClock(DateTimeOffset now) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => now;
    }
}
