using System.Data.Common;
using HomeOps.Data.Monitoring;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;

namespace HomeOps.Data.Tests;

/// <summary>§13.3, REC27 : résultats, contrôles immédiats, vérifications de conteneur et de prise terminés purgés après 30 jours, audit après 90 jours, sessions à leur expiration, le reste conservé.</summary>
public sealed class RetentionTests(PostgresFixture pg) : IClassFixture<PostgresFixture>
{
    [Fact]
    public async Task Results_older_than_thirty_days_are_purged()
    {
        var ct = TestContext.Current.CancellationToken;
        var database = await pg.CreateDatabaseAsync("retention");
        await PostgresFixture.MigrateAsync(database);
        var now = new DateTimeOffset(2026, 12, 1, 8, 0, 0, TimeSpan.Zero);
        await using var db = PostgresFixture.Context(database);
        var service = new Service { Id = Guid.NewGuid(), Name = "NAS", NormalizedName = "NAS", Address = "nas.lan" };
        var probe = new Probe
        {
            Id = Guid.NewGuid(), ServiceId = service.Id, Name = "TCP", Type = ProbeType.Tcp, Target = "nas.lan", Port = 445,
            IntervalSeconds = 60, TimeoutSeconds = 5, FailThreshold = 3, SuccessThreshold = 2,
        };
        ProbeResult Result(TimeSpan age) => new()
        {
            Id = Guid.NewGuid(), ExecutionId = Guid.NewGuid(), ProbeId = probe.Id, ProbeRevision = 1, StartedAt = now - age,
            ObservedAt = now - age, Outcome = ProbeOutcome.Pass,
        };
        CheckRequest Request(TimeSpan age, CheckRequestState state) => new()
        {
            Id = Guid.NewGuid(), ProbeId = probe.Id, IdempotencyKey = Guid.NewGuid(), RequestedAt = now - age, State = state,
        };
        ContainerCheck Check(TimeSpan age, ContainerCheckState state) => new()
        {
            Id = Guid.NewGuid(), ContainerId = new string('a', 64), RequestedAt = now - age, State = state,
            ResultCode = state == ContainerCheckState.Failed ? "CONNECTOR_UNREACHABLE" : null,
        };
        Notification Mail(TimeSpan age, NotificationState state) => new()
        {
            Id = Guid.NewGuid(), EventKey = $"test:{Guid.NewGuid()}", Recipient = "admin@example.com", Type = NotificationType.Test, State = state,
            NextAttemptAt = now, CreatedAt = now - age,
        };
        db.AddRange(service, probe, Result(TimeSpan.FromDays(31)), Result(TimeSpan.FromDays(30.5)), Result(TimeSpan.FromDays(29)),
            Request(TimeSpan.FromDays(31), CheckRequestState.Done), Request(TimeSpan.FromDays(1), CheckRequestState.Done),
            Check(TimeSpan.FromDays(31), ContainerCheckState.Failed), Check(TimeSpan.FromDays(31), ContainerCheckState.Pending),
            Check(TimeSpan.FromDays(1), ContainerCheckState.Failed),
            Mail(TimeSpan.FromDays(31), NotificationState.Sent), Mail(TimeSpan.FromDays(31), NotificationState.Pending), Mail(TimeSpan.FromDays(1), NotificationState.Failed));
        await db.SaveChangesAsync(ct);

        Assert.Equal(2, await db.PurgeAsync(now, ct));

        Assert.Equal(now - TimeSpan.FromDays(29), await db.ProbeResults.Select(r => r.ObservedAt).SingleAsync(ct));
        Assert.Equal(now - TimeSpan.FromDays(1), await db.CheckRequests.Select(r => r.RequestedAt).SingleAsync(ct));
        Assert.Equal([ContainerCheckState.Pending, ContainerCheckState.Failed],
            await db.ContainerChecks.OrderBy(c => c.RequestedAt).Select(c => c.State).ToListAsync(ct));
        Assert.Equal([NotificationState.Pending, NotificationState.Failed], await db.Notifications.OrderBy(n => n.CreatedAt).Select(n => n.State).ToListAsync(ct));
    }

    /// <summary>REQ-B02 : par lots de 1000, repris jusqu'au dernier.</summary>
    [Fact]
    public async Task Results_are_purged_batch_after_batch_until_none_is_left()
    {
        var ct = TestContext.Current.CancellationToken;
        var database = await pg.CreateDatabaseAsync("retention_batches");
        await PostgresFixture.MigrateAsync(database);
        var now = new DateTimeOffset(2026, 12, 1, 8, 0, 0, TimeSpan.Zero);
        var batches = new ResultDeletes();
        var options = new DbContextOptionsBuilder<HomeOpsDbContext>();
        HomeOpsDbContext.Configure(options, database).AddInterceptors(batches);
        await using var db = new HomeOpsDbContext(options.Options);
        var service = new Service { Id = Guid.NewGuid(), Name = "NAS", NormalizedName = "NAS", Address = "nas.lan" };
        var probe = new Probe
        {
            Id = Guid.NewGuid(), ServiceId = service.Id, Name = "TCP", Type = ProbeType.Tcp, Target = "nas.lan", Port = 445,
            IntervalSeconds = 60, TimeoutSeconds = 5, FailThreshold = 3, SuccessThreshold = 2,
        };
        db.AddRange(service, probe);
        await db.SaveChangesAsync(ct);
        var old = now.AddDays(-31);
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO probe_result (id, execution_id, probe_id, probe_revision, mode_revision, started_at, observed_at, duration_ms, outcome)
            SELECT gen_random_uuid(), gen_random_uuid(), {probe.Id}, 1, 0, {old} - n * interval '1 minute', {old} - n * interval '1 minute', 5, 'PASS'
            FROM generate_series(1, 2001) n
            """, ct);

        Assert.Equal(2001, await db.PurgeAsync(now, ct));
        Assert.Equal([1000, 1000, 1], batches.Sizes);
        Assert.False(await db.ProbeResults.AnyAsync(ct));
    }

    /// <summary>Lignes supprimées par chaque lot de résultats.</summary>
    private sealed class ResultDeletes : DbCommandInterceptor
    {
        public List<int> Sizes { get; } = [];

        public override ValueTask<int> NonQueryExecutedAsync(DbCommand command, CommandExecutedEventData eventData, int result,
            CancellationToken cancellationToken = default)
        {
            if (command.CommandText.StartsWith("DELETE FROM probe_result", StringComparison.Ordinal))
                Sizes.Add(result);
            return ValueTask.FromResult(result);
        }
    }

    /// <summary>REC27 : un incident ancien garde son résumé, ses dates et ses notes quand ses résultats sont purgés.</summary>
    [Fact]
    public async Task An_old_incident_keeps_its_summary_and_notes_once_its_results_are_purged()
    {
        var ct = TestContext.Current.CancellationToken;
        var database = await pg.CreateDatabaseAsync("retention_incident");
        await PostgresFixture.MigrateAsync(database);
        var now = new DateTimeOffset(2026, 12, 1, 8, 0, 0, TimeSpan.Zero);
        await using var db = PostgresFixture.Context(database);
        var service = new Service { Id = Guid.NewGuid(), Name = "NAS", NormalizedName = "NAS", Address = "nas.lan", Mode = ServiceMode.Suspended };
        var probe = new Probe
        {
            Id = Guid.NewGuid(), ServiceId = service.Id, Name = "TCP", Type = ProbeType.Tcp, Target = "nas.lan", Port = 445,
            IntervalSeconds = 60, TimeoutSeconds = 5, FailThreshold = 3, SuccessThreshold = 2,
        };
        ProbeResult Result(int days, ProbeOutcome outcome) => new()
        {
            Id = Guid.NewGuid(), ExecutionId = Guid.NewGuid(), ProbeId = probe.Id, ProbeRevision = 1, StartedAt = now.AddDays(-days),
            ObservedAt = now.AddDays(-days), Outcome = outcome, ErrorCode = outcome == ProbeOutcome.Fail ? ProbeErrors.ConnectionRefused : null,
        };
        var incident = new Incident
        {
            Id = Guid.NewGuid(), ProbeId = probe.Id, ProbeRevision = 1, TargetSnapshot = "nas.lan:445", TypeSnapshot = ProbeType.Tcp,
            Status = IncidentStatus.Resolved, FirstFailureAt = now.AddDays(-40).AddMinutes(-2), OpenedAt = now.AddDays(-40),
            AcknowledgedAt = now.AddDays(-39), ResolvedAt = now.AddDays(-35),
        };
        var notes = new[]
        {
            new IncidentNote { Id = Guid.NewGuid(), IncidentId = incident.Id, CreatedAt = now.AddDays(-39), Text = "Disque remplacé" },
            new IncidentNote { Id = Guid.NewGuid(), IncidentId = incident.Id, CreatedAt = now.AddDays(-35), Text = "Volume reconstruit" },
        };
        var (outage, recovery, last, boundary, recent) =
            (Result(40, ProbeOutcome.Fail), Result(35, ProbeOutcome.Pass), Result(31, ProbeOutcome.Pass), Result(30, ProbeOutcome.Pass), Result(29, ProbeOutcome.Pass));
        // Service suspendu depuis 31 jours : le dernier résultat appliqué est purgé, l'état de la sonde reste.
        var state = new ProbeState { ProbeId = probe.Id, SuccessStreak = 2, LastAppliedResultId = last.Id, HealthState = HealthState.Up };
        var opened = new Notification
        {
            Id = Guid.NewGuid(), EventKey = $"incident-opened:{incident.Id}", Recipient = "admin@example.com", Type = NotificationType.IncidentOpened,
            State = NotificationState.Sent, IncidentId = incident.Id, NextAttemptAt = now.AddDays(-40), CreatedAt = now.AddDays(-40),
        };
        db.AddRange(service, probe, outage, recovery, last, boundary, recent, incident, notes[0], notes[1], state, opened);
        await db.SaveChangesAsync(ct);
        db.ChangeTracker.Clear();

        Assert.Equal(3, await db.PurgeAsync(now, ct));

        Assert.Equal([boundary.Id, recent.Id], await db.ProbeResults.OrderBy(r => r.ObservedAt).Select(r => r.Id).ToListAsync(ct));
        var kept = await db.Incidents.SingleAsync(ct);
        Assert.Equivalent(incident, kept, strict: true);
        Assert.Equal(["Disque remplacé", "Volume reconstruit"], await db.IncidentNotes.OrderBy(n => n.CreatedAt).Select(n => n.Text).ToListAsync(ct));
        var keptState = await db.ProbeStates.SingleAsync(ct);
        Assert.Null(keptState.LastAppliedResultId);
        Assert.Equal((2, HealthState.Up), (keptState.SuccessStreak, keptState.HealthState));
        Assert.False(await db.Notifications.AnyAsync(ct));
        var status = (await db.StatusesAsync([service.Id], now, ct))[service.Id];
        Assert.Equal((Availability.Unknown, "Données périmées"), (status.Availability, status.Reason));
    }

    [Fact]
    public async Task Audit_older_than_ninety_days_and_expired_sessions_are_purged()
    {
        var ct = TestContext.Current.CancellationToken;
        var database = await pg.CreateDatabaseAsync("retention_audit");
        await PostgresFixture.MigrateAsync(database);
        var now = new DateTimeOffset(2026, 12, 1, 8, 0, 0, TimeSpan.Zero);
        await using var db = PostgresFixture.Context(database);
        AuditEvent Event(int days) => new()
        {
            Id = Guid.NewGuid(), OccurredAt = now.AddDays(-days), ActorType = ActorType.System, Action = "test", Outcome = AuditOutcome.Success,
        };
        AuthSession Session(byte id, double hours) => new()
        {
            IdHash = [id], PrincipalType = PrincipalType.Kiosk, CredentialVersion = "v1", CreatedAt = now.AddDays(-30), LastSeenAt = now.AddDays(-1),
            ExpiresAt = now.AddHours(hours), AbsoluteExpiresAt = now.AddHours(hours),
        };
        db.AddRange(Event(91), Event(90), Event(89), Session(1, -1), Session(2, 1));
        await db.SaveChangesAsync(ct);

        await db.PurgeAsync(now, ct);

        Assert.Equal([now.AddDays(-90), now.AddDays(-89)], await db.Set<AuditEvent>().OrderBy(e => e.OccurredAt).Select(e => e.OccurredAt).ToListAsync(ct));
        Assert.Equal([2], (await db.Set<AuthSession>().SingleAsync(ct)).IdHash);
    }

    [Fact]
    public async Task Energy_history_older_than_thirty_days_is_purged_without_breaking_references()
    {
        var ct = TestContext.Current.CancellationToken;
        var database = await pg.CreateDatabaseAsync("retention_energy");
        await PostgresFixture.MigrateAsync(database);
        var now = new DateTimeOffset(2026, 12, 1, 8, 0, 0, TimeSpan.Zero);
        await using var db = PostgresFixture.Context(database);
        var source = new EnergySource
        {
            Id = Guid.NewGuid(), DeviceIdentity = "shellypmmini", Kind = EnergySourceKind.Real, Enabled = true, ConfiguredAt = now.AddDays(-60),
            Address = "192.0.2.50", MaxPowerW = 3680,
        };
        var old = new EnergyEpoch
        {
            Id = Guid.NewGuid(), SourceId = source.Id, StartedAt = now.AddDays(-40), EndedAt = now.AddDays(-35), Reason = EpochReason.FirstReference,
        };
        var current = new EnergyEpoch { Id = Guid.NewGuid(), SourceId = source.Id, StartedAt = now.AddDays(-35), Reason = EpochReason.CounterReset };
        EnergyReading Reading(EnergyEpoch epoch, int days, decimal? wh) => new()
        {
            Id = Guid.NewGuid(), SourceId = source.Id, EpochId = epoch.Id, ObservedAt = now.AddDays(-days), PowerW = wh is null ? null : 10, TotalWh = wh,
            Quality = wh is null ? ReadingQuality.Error : ReadingQuality.Valid, ErrorCode = wh is null ? "TIMEOUT" : null,
        };
        EnergyInterval Interval(EnergyReading start, EnergyReading end) => new()
        {
            Id = Guid.NewGuid(), SourceId = source.Id, EpochId = start.EpochId!.Value, StartReadingId = start.Id, EndReadingId = end.Id,
            StartAt = start.ObservedAt, EndAt = end.ObservedAt, DeltaWh = end.TotalWh!.Value - start.TotalWh!.Value,
        };
        var (a, b) = (Reading(old, 40, 100), Reading(old, 36, 200));
        var (boundary, c, d) = (Reading(current, 35, 5), Reading(current, 29, 50), Reading(current, 1, 80));
        db.AddRange(source, old, current, a, b, boundary, Reading(current, 32, null), c, d, Interval(a, b), Interval(boundary, c), Interval(c, d));
        await db.SaveChangesAsync(ct);

        await db.PurgeAsync(now, ct);

        Assert.Equal([boundary.Id, c.Id, d.Id], await db.EnergyReadings.OrderBy(r => r.ObservedAt).Select(r => r.Id).ToListAsync(ct));
        Assert.Equal(2, await db.EnergyIntervals.CountAsync(ct));
        Assert.Equal(current.Id, await db.EnergyEpochs.Select(e => e.Id).SingleAsync(ct));
        Assert.Equal(source.Id, await db.EnergySources.Select(s => s.Id).SingleAsync(ct));
    }

    [Fact]
    public async Task Plug_tests_and_sources_disabled_for_thirty_days_without_history_are_purged()
    {
        var ct = TestContext.Current.CancellationToken;
        var database = await pg.CreateDatabaseAsync("retention_energy_sources");
        await PostgresFixture.MigrateAsync(database);
        var now = new DateTimeOffset(2026, 12, 1, 8, 0, 0, TimeSpan.Zero);
        await using var db = PostgresFixture.Context(database);
        EnergySource Source(string identity, bool enabled, int days) => new()
        {
            Id = Guid.NewGuid(), DeviceIdentity = identity, Kind = EnergySourceKind.Real, Enabled = enabled, ConfiguredAt = now.AddDays(-days),
            Address = "192.168.1.50", CredentialProtected = [1, 2, 3], MaxPowerW = 3680,
        };
        EnergyCheck Check(int days, EnergyCheckState state) => new()
        {
            Id = Guid.NewGuid(), Address = "192.168.1.50", RequestedAt = now.AddDays(-days), State = state,
            ResultCode = state == EnergyCheckState.Failed ? "TIMEOUT" : null, CredentialProtected = state == EnergyCheckState.Pending ? [1] : null,
        };
        var (forgotten, withHistory, recent, active) = (Source("a", false, 31), Source("b", false, 31), Source("c", false, 29), Source("d", true, 60));
        var epoch = new EnergyEpoch { Id = Guid.NewGuid(), SourceId = withHistory.Id, StartedAt = now.AddDays(-5), Reason = EpochReason.FirstReference };
        db.AddRange(forgotten, withHistory, recent, active, epoch,
            Check(31, EnergyCheckState.Failed), Check(31, EnergyCheckState.Pending), Check(1, EnergyCheckState.Failed));
        await db.SaveChangesAsync(ct);

        await db.PurgeAsync(now, ct);

        Assert.Equal(["b", "c", "d"], await db.EnergySources.OrderBy(s => s.DeviceIdentity).Select(s => s.DeviceIdentity).ToListAsync(ct));
        Assert.Equal([EnergyCheckState.Pending, EnergyCheckState.Failed],
            await db.EnergyChecks.OrderBy(c => c.RequestedAt).Select(c => c.State).ToListAsync(ct));
    }
}
