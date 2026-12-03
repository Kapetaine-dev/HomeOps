using Microsoft.EntityFrameworkCore;

namespace HomeOps.Data.Tests;

/// <summary>§13.3 : résultats, contrôles immédiats et vérifications de conteneur terminés purgés après 30 jours, le reste conservé.</summary>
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
}
