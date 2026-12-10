using HomeOps.Data.Monitoring;
using Microsoft.EntityFrameworkCore;

namespace HomeOps.Data.Tests;

/// <summary>REC12, REC14 et REC15 : machine des incidents, modes de surveillance et disponibilité agrégée.</summary>
public sealed class ObservationTests(PostgresFixture pg) : IClassFixture<PostgresFixture>
{
    private static readonly DateTimeOffset T0 = new(2026, 12, 1, 8, 0, 0, TimeSpan.Zero);
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private sealed class Lab(string connectionString, Guid serviceId, Guid probeId)
    {
        public Guid ServiceId => serviceId;
        public Guid ProbeId => probeId;
        private int minute;

        public HomeOpsDbContext Db() => PostgresFixture.Context(connectionString);

        /// <summary>Enregistre et applique un résultat comme le worker, une minute après le précédent.</summary>
        public async Task ObserveAsync(ProbeOutcome outcome, int? probeRevision = null, int? modeRevision = null,
            TimeSpan? validity = null, string? certificate = null)
        {
            await using var db = Db();
            await using var tx = await db.Database.BeginTransactionAsync(Ct);
            var (probe, service) = (await db.LockAsync(probeId, Ct))!.Value;
            var at = T0.AddMinutes(++minute);
            var result = new ProbeResult
            {
                Id = Guid.CreateVersion7(), ExecutionId = Guid.CreateVersion7(), ProbeId = probeId, ProbeRevision = probeRevision ?? probe.Revision,
                ModeRevision = modeRevision ?? service.ModeRevision, StartedAt = at, ObservedAt = at.AddSeconds(1), Outcome = outcome,
                TlsNotAfter = at.AddSeconds(1) + validity, Fingerprint = validity is null ? null : certificate,
            };
            db.ProbeResults.Add(result);
            await db.ApplyAsync(probe, service, result, Ct);
            await db.SaveChangesAsync(Ct);
            await tx.CommitAsync(Ct);
        }

        public async Task SequenceAsync(string outcomes)
        {
            foreach (var outcome in outcomes.Split(' '))
                await ObserveAsync(outcome == "PASS" ? ProbeOutcome.Pass : outcome == "FAIL" ? ProbeOutcome.Fail : ProbeOutcome.ErrorInternal);
        }

        public async Task<List<Incident>> IncidentsAsync()
        {
            await using var db = Db();
            return await db.Incidents.AsNoTracking().OrderBy(i => i.OpenedAt).ToListAsync(Ct);
        }

        public async Task<List<Notification>> NotificationsAsync()
        {
            await using var db = Db();
            return await db.Notifications.AsNoTracking().OrderBy(n => n.CreatedAt).ThenBy(n => n.Type).ToListAsync(Ct);
        }

        public async Task<ProbeState> StateAsync()
        {
            await using var db = Db();
            return await db.ProbeStates.AsNoTracking().SingleAsync(Ct);
        }

        public async Task ModeAsync(ServiceMode mode, DateTimeOffset now, TimeSpan? duration = null)
        {
            await using var db = Db();
            await using var tx = await db.Database.BeginTransactionAsync(Ct);
            var service = (await db.LockServiceAsync(serviceId, Ct))!;
            await db.ChangeAsync(service, mode, now, Ct, now + duration);
            await db.SaveChangesAsync(Ct);
            await tx.CommitAsync(Ct);
        }
    }

    private async Task<Lab> LabAsync(ProbeType type = ProbeType.Http, string? recipient = "admin@example.com")
    {
        var connectionString = await pg.CreateDatabaseAsync("o" + Guid.NewGuid().ToString("N"));
        await PostgresFixture.MigrateAsync(connectionString);
        await using var db = PostgresFixture.Context(connectionString);
        var service = new Service { Id = Guid.NewGuid(), Name = "Nextcloud", NormalizedName = "NEXTCLOUD", Address = "nas.lan" };
        var probe = new Probe
        {
            Id = Guid.NewGuid(), ServiceId = service.Id, Name = "HTTP", Type = type, Target = type == ProbeType.Http ? "https://192.0.2.10/" : "192.0.2.10",
            Port = type == ProbeType.Http ? null : 443, ExpectedStatus = type == ProbeType.Http ? (short)200 : null,
            IntervalSeconds = type == ProbeType.Tls ? 3600 : 60, TimeoutSeconds = 5, FailThreshold = 3, SuccessThreshold = 2,
        };
        // Ligne des réglages créée par l'initialisation ; les autres valeurs prennent les défauts du schéma.
        db.AddRange(service, probe, new ProbeState { ProbeId = probe.Id }, new InstanceSettings { NotificationEmail = recipient });
        await db.SaveChangesAsync(Ct);
        return new Lab(connectionString, service.Id, probe.Id);
    }

    [Fact]
    public async Task The_pulse_merges_the_last_checks_of_active_availability_probes_oldest_first()
    {
        var lab = await LabAsync();
        await lab.SequenceAsync(string.Join(' ', Enumerable.Repeat("PASS", Pulses.Count)) + " FAIL ERROR");
        await using var db = lab.Db();
        var now = T0.AddMinutes(Pulses.Count + 3);
        // Seconde sonde du service, contrôlée entre les deux derniers contrôles de la première ; une sonde TLS reste hors du
        // pouls, comme de l'état du service (§8.3).
        var tcp = new Probe
        {
            Id = Guid.NewGuid(), ServiceId = lab.ServiceId, Name = "SSH", Type = ProbeType.Tcp, Target = "192.0.2.10", Port = 22,
            IntervalSeconds = 60, TimeoutSeconds = 5, FailThreshold = 3, SuccessThreshold = 2,
        };
        var tls = new Probe
        {
            Id = Guid.NewGuid(), ServiceId = lab.ServiceId, Name = "Certificat", Type = ProbeType.Tls, Target = "192.0.2.10", Port = 443,
            IntervalSeconds = 3600, TimeoutSeconds = 5, FailThreshold = 1, SuccessThreshold = 1,
        };
        db.AddRange(tcp, tls, Result(tcp, T0.AddMinutes(31.5), 7), Result(tls, T0.AddMinutes(32.5), 9));
        await db.SaveChangesAsync(Ct);

        var beats = (await db.PulsesAsync([lab.ServiceId], now, Ct))[lab.ServiceId];
        Assert.Equal(Pulses.Count, beats.Count);
        Assert.Equal(T0.AddMinutes(4).AddSeconds(1), beats[0].ObservedAt);
        Assert.Equal([(ProbeOutcome.Pass, 0), (ProbeOutcome.Fail, 0), (ProbeOutcome.Fail, 7), (ProbeOutcome.ErrorInternal, 0)],
            beats.TakeLast(4).Select(b => (b.Outcome, b.DurationMs)));
        Assert.Contains("JOIN LATERAL", db.Recent([lab.ServiceId], now).ToQueryString()); // au plus 30 lignes lues par sonde, par l'index
        Assert.Empty((await db.PulsesAsync([lab.ServiceId], now.AddDays(2), Ct))[lab.ServiceId]);
        await db.Probes.ExecuteUpdateAsync(s => s.SetProperty(p => p.RetiredAt, now), Ct);
        Assert.Empty((await db.PulsesAsync([lab.ServiceId], now, Ct))[lab.ServiceId]);

        static ProbeResult Result(Probe probe, DateTimeOffset at, int durationMs) => new()
        {
            Id = Guid.CreateVersion7(), ExecutionId = Guid.CreateVersion7(), ProbeId = probe.Id, ProbeRevision = probe.Revision,
            ModeRevision = 1, StartedAt = at, ObservedAt = at, DurationMs = durationMs, Outcome = ProbeOutcome.Fail,
        };
    }

    [Fact]
    public async Task An_incident_opens_at_the_third_consecutive_failure_and_resolves_after_two_successes()
    {
        var lab = await LabAsync();

        await lab.SequenceAsync("FAIL FAIL PASS FAIL FAIL");
        Assert.Empty(await lab.IncidentsAsync());
        await lab.SequenceAsync("FAIL");
        var opened = Assert.Single(await lab.IncidentsAsync());
        Assert.Equal((IncidentStatus.Open, T0.AddMinutes(6).AddSeconds(1), T0.AddMinutes(4)), (opened.Status, opened.OpenedAt, opened.FirstFailureAt));
        Assert.Equal("https://192.0.2.10/", opened.TargetSnapshot);

        await lab.SequenceAsync("PASS FAIL PASS");
        Assert.Equal(IncidentStatus.Open, Assert.Single(await lab.IncidentsAsync()).Status);
        await lab.SequenceAsync("PASS");

        var resolved = Assert.Single(await lab.IncidentsAsync());
        Assert.Equal((IncidentStatus.Resolved, T0.AddMinutes(10).AddSeconds(1)), (resolved.Status, resolved.ResolvedAt));
        Assert.Equal((0, 2, HealthState.Up), ((await lab.StateAsync()).FailStreak, (await lab.StateAsync()).SuccessStreak, (await lab.StateAsync()).HealthState));
    }

    [Fact]
    public async Task Internal_errors_tls_probes_and_stale_revisions_decide_nothing()
    {
        var lab = await LabAsync();
        await lab.SequenceAsync("FAIL FAIL ERROR");
        await lab.ObserveAsync(ProbeOutcome.Fail, probeRevision: 0);
        await lab.ObserveAsync(ProbeOutcome.Fail, modeRevision: 99);
        Assert.Empty(await lab.IncidentsAsync());
        Assert.Equal(2, (await lab.StateAsync()).FailStreak);

        var tls = await LabAsync(ProbeType.Tls);
        await tls.SequenceAsync("FAIL FAIL FAIL FAIL");
        Assert.Empty(await tls.IncidentsAsync());
        Assert.Equal((0, HealthState.Unknown), ((await tls.StateAsync()).FailStreak, (await tls.StateAsync()).HealthState));
    }

    [Fact]
    public async Task Maintenance_opens_nothing_but_lets_an_existing_incident_recover()
    {
        var lab = await LabAsync();
        await lab.ModeAsync(ServiceMode.Maintenance, T0, TimeSpan.FromHours(1));
        await lab.SequenceAsync("FAIL FAIL FAIL FAIL");
        Assert.Empty(await lab.IncidentsAsync());
        Assert.Equal(HealthState.Down, (await lab.StateAsync()).HealthState);

        await lab.ModeAsync(ServiceMode.Normal, T0.AddMinutes(30));
        Assert.Equal((0, HealthState.Unknown), ((await lab.StateAsync()).FailStreak, (await lab.StateAsync()).HealthState));
        await lab.SequenceAsync("FAIL FAIL FAIL");
        Assert.Single(await lab.IncidentsAsync());
        await lab.ModeAsync(ServiceMode.Maintenance, T0.AddMinutes(40), TimeSpan.FromHours(1));
        await lab.SequenceAsync("PASS PASS");

        Assert.Equal(IncidentStatus.Resolved, Assert.Single(await lab.IncidentsAsync()).Status);
    }

    [Fact]
    public async Task A_suspended_service_keeps_its_incident_and_records_without_deciding()
    {
        var lab = await LabAsync();
        await lab.SequenceAsync("FAIL FAIL FAIL");
        await lab.ModeAsync(ServiceMode.Suspended, T0.AddMinutes(10));

        await lab.SequenceAsync("PASS PASS PASS");

        Assert.Equal(IncidentStatus.Open, Assert.Single(await lab.IncidentsAsync()).Status);
        await using var db = lab.Db();
        Assert.Equal(6, await db.ProbeResults.CountAsync(Ct));
        Assert.Null(await db.Maintenances.FirstOrDefaultAsync(Ct));
    }

    [Fact]
    public async Task An_expired_maintenance_ends_at_its_deadline_with_counters_reset()
    {
        var lab = await LabAsync();
        await lab.ModeAsync(ServiceMode.Maintenance, T0, TimeSpan.FromMinutes(5));
        await lab.SequenceAsync("FAIL FAIL");
        await using var db = lab.Db();
        var before = await db.Services.AsNoTracking().SingleAsync(Ct);

        Assert.Equal(0, await db.EndExpiredMaintenancesAsync(T0.AddMinutes(4), Ct));
        Assert.Equal(1, await db.EndExpiredMaintenancesAsync(T0.AddHours(2), Ct));

        var service = await db.Services.AsNoTracking().SingleAsync(Ct);
        Assert.Equal((ServiceMode.Normal, before.ModeRevision + 1), (service.Mode, service.ModeRevision));
        Assert.Equal(T0.AddMinutes(5), await db.Maintenances.Select(m => m.EndedAt).SingleAsync(Ct));
        Assert.Equal(0, (await lab.StateAsync()).FailStreak);
        Assert.Null(await db.Probes.Select(p => p.NextDueAt).SingleAsync(Ct));
    }

    [Fact]
    public async Task A_mode_change_waits_for_a_probe_edit_instead_of_deadlocking()
    {
        var lab = await LabAsync();
        // Modification d'une sonde par le Web : sonde verrouillée, puis son état écrit.
        await using var edit = lab.Db();
        await using var tx = await edit.Database.BeginTransactionAsync(Ct);
        await edit.Database.ExecuteSqlInterpolatedAsync($"SELECT 1 FROM probe WHERE id = {lab.ProbeId} FOR UPDATE", Ct);
        var change = lab.ModeAsync(ServiceMode.Suspended, T0);
        await Task.Delay(500, Ct);
        await edit.ProbeStates.ExecuteUpdateAsync(u => u.SetProperty(s => s.FailStreak, 1), Ct);
        await tx.CommitAsync(Ct);

        await change; // un interblocage lèverait ici ou dans la modification
        Assert.Equal(0, (await lab.StateAsync()).FailStreak);
        await using var db = lab.Db();
        Assert.Equal(ServiceMode.Suspended, await db.Services.Select(s => s.Mode).SingleAsync(Ct));
    }

    [Fact]
    public async Task An_opening_mail_is_queued_with_the_incident_and_a_resolution_only_after_it_was_accepted()
    {
        var lab = await LabAsync();
        await lab.SequenceAsync("FAIL FAIL FAIL");
        var opening = Assert.Single(await lab.NotificationsAsync());
        var incident = Assert.Single(await lab.IncidentsAsync());
        Assert.Equal((NotificationType.IncidentOpened, NotificationState.Pending, incident.Id, $"incident-opened:{incident.Id}"),
            (opening.Type, opening.State, opening.IncidentId, opening.EventKey));

        // Rétabli avant tout envoi : l'ouverture est annulée et le rétablissement ne part pas seul.
        await lab.SequenceAsync("PASS PASS");
        Assert.Equal(NotificationState.Canceled, Assert.Single(await lab.NotificationsAsync()).State);

        await lab.SequenceAsync("FAIL FAIL FAIL");
        await using (var db = lab.Db())
            await db.Notifications.Where(n => n.State == NotificationState.Pending).ExecuteUpdateAsync(u => u.SetProperty(n => n.State, NotificationState.Sent), Ct);
        await lab.SequenceAsync("PASS PASS");
        var resolved = (await lab.NotificationsAsync()).Last();
        Assert.Equal((NotificationType.IncidentResolved, NotificationState.Pending), (resolved.Type, resolved.State));
    }

    [Fact]
    public async Task An_opening_maybe_accepted_stops_retrying_and_lets_the_recovery_be_announced()
    {
        var lab = await LabAsync();
        await lab.SequenceAsync("FAIL FAIL FAIL");
        await using (var db = lab.Db())
            await db.Notifications.ExecuteUpdateAsync(u => u.SetProperty(n => n.LastError, Outbox.Uncertain).SetProperty(n => n.Attempts, (short)1), Ct);

        await lab.SequenceAsync("PASS PASS");

        Assert.Equal([(NotificationType.IncidentOpened, NotificationState.Unknown), (NotificationType.IncidentResolved, NotificationState.Pending)],
            (await lab.NotificationsAsync()).Select(n => (n.Type, n.State)));
    }

    [Fact]
    public async Task No_mail_without_recipient_nor_for_a_recovery_in_maintenance()
    {
        var silent = await LabAsync(recipient: null);
        await silent.SequenceAsync("FAIL FAIL FAIL");
        Assert.Single(await silent.IncidentsAsync());
        Assert.Empty(await silent.NotificationsAsync());

        var lab = await LabAsync();
        await lab.SequenceAsync("FAIL FAIL FAIL");
        await using (var db = lab.Db())
            await db.Notifications.ExecuteUpdateAsync(u => u.SetProperty(n => n.State, NotificationState.Sent), Ct);
        await lab.ModeAsync(ServiceMode.Maintenance, T0.AddMinutes(10), TimeSpan.FromHours(1));
        await lab.SequenceAsync("PASS PASS");
        Assert.Equal(IncidentStatus.Resolved, Assert.Single(await lab.IncidentsAsync()).Status);
        Assert.Single(await lab.NotificationsAsync());
    }

    [Fact]
    public async Task A_certificate_episode_sends_one_warning_until_a_different_certificate_is_valid_again()
    {
        var lab = await LabAsync(ProbeType.Tls);
        var days = (double d) => TimeSpan.FromDays(d);
        await lab.ObserveAsync(ProbeOutcome.Pass, validity: days(31), certificate: "A");
        Assert.Empty(await lab.NotificationsAsync());
        // Durée exacte : 30 jours moins une seconde, sous le seuil de 30 jours.
        await lab.ObserveAsync(ProbeOutcome.Pass, validity: days(30) - TimeSpan.FromSeconds(1), certificate: "A");
        var warning = Assert.Single(await lab.NotificationsAsync());
        Assert.Equal((NotificationType.TlsWarning, lab.ProbeId), (warning.Type, warning.ProbeId));
        await lab.ObserveAsync(ProbeOutcome.Fail, validity: days(-1), certificate: "A");
        await lab.ObserveAsync(ProbeOutcome.Pass, validity: days(10), certificate: "B");
        await lab.ObserveAsync(ProbeOutcome.Fail);
        Assert.Single(await lab.NotificationsAsync());
        Assert.Equal("A", (await lab.StateAsync()).TlsEpisodeFingerprint);

        await lab.ObserveAsync(ProbeOutcome.Pass, validity: days(90), certificate: "C");
        Assert.Null((await lab.StateAsync()).TlsEpisodeFingerprint);
        await lab.ObserveAsync(ProbeOutcome.Pass, validity: days(5), certificate: "C");
        Assert.Equal(2, (await lab.NotificationsAsync()).Count);
    }

    [Fact]
    public async Task The_certificate_warning_stays_after_a_failed_negotiation()
    {
        var lab = await LabAsync(ProbeType.Tls);
        await lab.ObserveAsync(ProbeOutcome.Pass, validity: TimeSpan.FromDays(5), certificate: "A");
        await lab.ObserveAsync(ProbeOutcome.Fail);

        await using var db = lab.Db();
        var status = (await db.StatusesAsync([lab.ServiceId], T0.AddHours(1), Ct))[lab.ServiceId];
        Assert.Equal((T0.AddMinutes(1).AddSeconds(1) + TimeSpan.FromDays(5), false), (status.CertificateExpiresAt, status.CertificateExpired));
    }

    [Fact]
    public async Task A_certificate_episode_seen_in_maintenance_warns_at_the_first_normal_check()
    {
        var lab = await LabAsync(ProbeType.Tls);
        await lab.ModeAsync(ServiceMode.Maintenance, T0, TimeSpan.FromHours(1));
        await lab.ObserveAsync(ProbeOutcome.Pass, validity: TimeSpan.FromDays(3), certificate: "A");
        Assert.NotNull((await lab.StateAsync()).TlsEpisodeStartedAt);
        Assert.Empty(await lab.NotificationsAsync());

        await lab.ModeAsync(ServiceMode.Normal, T0.AddMinutes(30));
        await lab.ObserveAsync(ProbeOutcome.Pass, validity: TimeSpan.FromDays(3), certificate: "A");

        Assert.Equal(NotificationType.TlsWarning, Assert.Single(await lab.NotificationsAsync()).Type);
        await using var db = lab.Db();
        Assert.NotNull((await db.StatusesAsync([lab.ServiceId], T0.AddHours(1), Ct))[lab.ServiceId].CertificateExpiresAt);
    }

    [Fact]
    public async Task The_displayed_availability_follows_incidents_freshness_and_unconfirmed_failures()
    {
        var lab = await LabAsync();
        await using var db = lab.Db();
        async Task<ServiceStatus> StatusAsync(DateTimeOffset now) => (await db.StatusesAsync([lab.ServiceId], now, Ct))[lab.ServiceId];

        Assert.Equal((Availability.Unknown, "En attente d'une observation"), ((await StatusAsync(T0)).Availability, (await StatusAsync(T0)).Reason));
        await lab.SequenceAsync("PASS");
        var fresh = T0.AddMinutes(2);
        Assert.Equal(Availability.Available, (await StatusAsync(fresh)).Availability);
        Assert.Equal(T0.AddMinutes(1).AddSeconds(1), (await StatusAsync(fresh)).ObservedAt);
        // Seuil strict de fraîcheur : 2 × 60 s + 5 s.
        Assert.Equal(Availability.Available, (await StatusAsync(T0.AddMinutes(1).AddSeconds(126))).Availability);
        Assert.Equal("Données périmées", (await StatusAsync(T0.AddMinutes(1).AddSeconds(127))).Reason);
        await lab.SequenceAsync("FAIL");
        Assert.Equal((Availability.Unknown, "Échec à confirmer"), ((await StatusAsync(T0.AddMinutes(3))).Availability, (await StatusAsync(T0.AddMinutes(3))).Reason));
        await lab.SequenceAsync("FAIL FAIL");
        Assert.Equal((Availability.Unavailable, "Incident en cours"), ((await StatusAsync(T0.AddMinutes(5))).Availability, (await StatusAsync(T0.AddMinutes(5))).Reason));
        Assert.Equal("Dernière panne confirmée, données périmées", (await StatusAsync(T0.AddHours(1))).Reason);
    }
}
