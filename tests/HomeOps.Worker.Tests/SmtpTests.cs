using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.RegularExpressions;
using HomeOps.Data;
using HomeOps.Data.Monitoring;
using HomeOps.Data.Tests;
using HomeOps.Worker.Notifications;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;

namespace HomeOps.Worker.Tests;

/// <summary>Relais SMTP de test, sans TLS : garde les commandes et le message reçus, répond selon le scénario.</summary>
public sealed partial class FakeSmtp
{
    public List<string> Commands { get; } = [];
    public string? Message { get; private set; }

    /// <summary>Réponse imposée à une commande (« CLOSE » coupe la connexion), sinon la réponse normale.</summary>
    public Func<string, string?> Reply { get; init; } = _ => null;

    /// <summary>Réponse imposée après la fin des données, et son délai.</summary>
    public string AfterData { get; init; } = "250 2.0.0 queued";
    public TimeSpan AfterDataDelay { get; init; }

    public async Task HandleAsync(Stream stream, CancellationToken ct)
    {
        using var reader = new StreamReader(stream, Encoding.UTF8);
        await using var writer = new StreamWriter(stream, Encoding.ASCII) { AutoFlush = true, NewLine = "\r\n" };
        await writer.WriteLineAsync("220 relais de test");
        while (await reader.ReadLineAsync(ct) is { } line)
        {
            lock (Commands)
                Commands.Add(line);
            var reply = Reply(line);
            if (reply is null && line == "DATA")
            {
                await writer.WriteLineAsync("354 fin par une ligne « . »");
                var message = new StringBuilder();
                while (await reader.ReadLineAsync(ct) is { } data && data != ".")
                    message.Append(data).Append("\r\n");
                Message = message.ToString();
                await Task.Delay(AfterDataDelay, ct);
                reply = AfterData;
            }
            reply ??= line.StartsWith("EHLO") ? "250-relais\r\n250 AUTH PLAIN" : line.StartsWith("AUTH") ? "235 2.7.0 authentifié"
                : line == "QUIT" ? "221 au revoir" : "250 OK";
            if (reply == "CLOSE")
                return;
            await writer.WriteLineAsync(reply);
            if (line == "QUIT")
                return;
        }
    }

    public string Header(string name) => Regex.Match(Message!, $"^{name}: ([^\r]*(?:\r\n [^\r]*)*)", RegexOptions.Multiline).Groups[1].Value;

    /// <summary>Objet décodé (mots RFC 2047) et corps décodé (base64).</summary>
    public (string Subject, string Body) Decoded() => (
        string.Concat(EncodedWord().Matches(Header("Subject")).Select(m => Encoding.UTF8.GetString(Convert.FromBase64String(m.Groups[1].Value)))),
        Encoding.UTF8.GetString(Convert.FromBase64String(Message![(Message!.IndexOf("\r\n\r\n") + 4)..].Replace("\r\n", ""))));

    [GeneratedRegex(@"=\?utf-8\?B\?([^?]*)\?=")]
    private static partial Regex EncodedWord();
}

/// <summary>REC16 : envoi SMTP, relances bornées, statut incertain, annulations et contenu des courriels.</summary>
public sealed class SmtpTests(PostgresFixture pg) : IClassFixture<PostgresFixture>
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static SmtpSettings Relay(int port) =>
        new("localhost", port, SmtpMode.None, null, null, "homeops@lab.test", new Uri("https://homeops.lan"), "Homelab");

    private static Mail Mail(string subject = "Objet") =>
        new("admin@example.com", subject, "Ligne 1\nLigne 2", "<1@lab.test>", new DateTimeOffset(2026, 12, 2, 8, 0, 0, TimeSpan.Zero));

    [Fact]
    public async Task A_mail_is_submitted_with_encoded_headers_and_body()
    {
        var smtp = new FakeSmtp();
        await using var server = new LocalServer(smtp.HandleAsync);

        var delivery = await new SmtpMailer(Relay(server.Port)).SendAsync(Mail("Incident ouvert : Nextcloud é\r\nBcc: intrus@example.com"), Ct);

        Assert.Equal(new Delivery(DeliveryOutcome.Sent), delivery);
        Assert.Contains("MAIL FROM:<homeops@lab.test>", smtp.Commands);
        Assert.Contains("RCPT TO:<admin@example.com>", smtp.Commands);
        Assert.Equal("<1@lab.test>", smtp.Header("Message-ID"));
        Assert.DoesNotContain("Bcc:", smtp.Message);
        var (subject, body) = smtp.Decoded();
        Assert.Equal("Incident ouvert : Nextcloud é\r\nBcc: intrus@example.com", subject);
        Assert.Equal("Ligne 1\r\nLigne 2", body);
    }

    [Theory]
    [InlineData("451 4.3.0 occupé", DeliveryOutcome.Retry, "SMTP_451")]
    [InlineData("550 5.1.1 inconnu", DeliveryOutcome.Failed, "SMTP_550")]
    public async Task A_refusal_is_retried_or_final_depending_on_its_class(string reply, DeliveryOutcome outcome, string code)
    {
        var smtp = new FakeSmtp { Reply = line => line.StartsWith("RCPT") ? reply : null };
        await using var server = new LocalServer(smtp.HandleAsync);

        Assert.Equal(new Delivery(outcome, code), await new SmtpMailer(Relay(server.Port)).SendAsync(Mail(), Ct));
    }

    [Fact]
    public async Task A_cut_after_the_data_is_uncertain_and_before_it_is_retried()
    {
        var after = new FakeSmtp { AfterData = "CLOSE" };
        await using var afterServer = new LocalServer(after.HandleAsync);
        var before = new FakeSmtp { Reply = line => line.StartsWith("MAIL") ? "CLOSE" : null };
        await using var beforeServer = new LocalServer(before.HandleAsync);

        Assert.Equal(new Delivery(DeliveryOutcome.Unknown, Outbox.Uncertain), await new SmtpMailer(Relay(afterServer.Port)).SendAsync(Mail(), Ct));
        Assert.Equal(new Delivery(DeliveryOutcome.Retry, "SMTP_CONNECTION"), await new SmtpMailer(Relay(beforeServer.Port)).SendAsync(Mail(), Ct));
    }

    [Fact]
    public async Task The_secret_is_sent_with_auth_plain_and_an_unreadable_one_is_retried_without_contacting_the_relay()
    {
        var secret = Path.GetTempFileName();
        await File.WriteAllTextAsync(secret, "s3cret\n", Ct);
        try
        {
            var smtp = new FakeSmtp();
            await using var server = new LocalServer(smtp.HandleAsync);
            var settings = Relay(server.Port) with { User = "homeops", PasswordFile = secret };

            Assert.Equal(DeliveryOutcome.Sent, (await new SmtpMailer(settings).SendAsync(Mail(), Ct)).Outcome);
            Assert.Contains("AUTH PLAIN " + Convert.ToBase64String(Encoding.UTF8.GetBytes("\0homeops\0s3cret")), smtp.Commands);

            var connections = server.Connections;
            var missing = settings with { PasswordFile = secret + ".absent" };
            Assert.Equal(new Delivery(DeliveryOutcome.Retry, "SMTP_SECRET"), await new SmtpMailer(missing).SendAsync(Mail(), Ct));
            Assert.Equal(connections, server.Connections);
        }
        finally
        {
            File.Delete(secret);
        }
    }

    [Fact]
    public async Task An_unreachable_relay_is_retried()
    {
        var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var port = ((IPEndPoint)listener.LocalEndpoint).Port;
        listener.Stop();

        Assert.Equal(new Delivery(DeliveryOutcome.Retry, "SMTP_CONNECTION"), await new SmtpMailer(Relay(port)).SendAsync(Mail(), Ct));
    }

    private sealed class Lab(string connectionString, ServiceProvider services) : IAsyncDisposable
    {
        public HomeOpsDbContext Db() => PostgresFixture.Context(connectionString);

        public NotificationSender Sender(SmtpSettings settings, DateTimeOffset now) =>
            new(services.GetRequiredService<IServiceScopeFactory>(), new SmtpMailer(settings), settings, new FixedClock(now), NullLogger<NotificationSender>.Instance);

        public async ValueTask DisposeAsync() => await services.DisposeAsync();
    }

    private sealed class FixedClock(DateTimeOffset now) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => now;
    }

    /// <summary>Instance initialisée avec un service, une sonde, un incident ouvert et son courriel d'ouverture en attente.</summary>
    private async Task<(Lab Lab, Notification Notification)> LabAsync(DateTimeOffset now, ServiceMode mode = ServiceMode.Normal)
    {
        var connectionString = await pg.CreateDatabaseAsync("m" + Guid.NewGuid().ToString("N"));
        await PostgresFixture.MigrateAsync(connectionString);
        var configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?> { ["ConnectionStrings:HomeOps"] = connectionString }).Build();
        var lab = new Lab(connectionString, new ServiceCollection().AddSingleton<IConfiguration>(configuration).AddHomeOpsDb().BuildServiceProvider());
        await using var db = lab.Db();
        var service = new Service { Id = Guid.NewGuid(), Name = "Nextcloud", NormalizedName = "NEXTCLOUD", Address = "nas.lan", Mode = mode };
        var probe = new Probe
        {
            Id = Guid.NewGuid(), ServiceId = service.Id, Name = "Accueil", Type = ProbeType.Http, Target = "https://192.0.2.10/", ExpectedStatus = 200,
            IntervalSeconds = 60, TimeoutSeconds = 5, FailThreshold = 3, SuccessThreshold = 2,
        };
        var incident = new Incident
        {
            Id = Guid.NewGuid(), ProbeId = probe.Id, ProbeRevision = 1, TargetSnapshot = probe.Target, TypeSnapshot = ProbeType.Http,
            Status = IncidentStatus.Open, FirstFailureAt = now.AddMinutes(-3), OpenedAt = now.AddMinutes(-1),
        };
        var notification = new Notification
        {
            Id = Guid.NewGuid(), EventKey = $"incident-opened:{incident.Id}", Recipient = "admin@example.com", Type = NotificationType.IncidentOpened,
            IncidentId = incident.Id, State = NotificationState.Pending, NextAttemptAt = now, CreatedAt = now.AddSeconds(-5),
        };
        db.AddRange(new InstanceSettings { NotificationEmail = "admin@example.com" }, service, probe, incident, notification);
        await db.SaveChangesAsync(Ct);
        return (lab, notification);
    }

    private static async Task<Notification> ReloadAsync(Lab lab)
    {
        await using var db = lab.Db();
        return await db.Notifications.AsNoTracking().SingleAsync(Ct);
    }

    [Fact]
    public async Task An_opening_mail_names_the_instance_service_probe_event_date_and_link()
    {
        var now = new DateTimeOffset(2026, 12, 2, 8, 0, 0, TimeSpan.Zero);
        var (lab, notification) = await LabAsync(now);
        await using var _ = lab;
        var smtp = new FakeSmtp();
        await using var server = new LocalServer(smtp.HandleAsync);

        await lab.Sender(Relay(server.Port), now).SendDueAsync(Ct);

        var sent = await ReloadAsync(lab);
        Assert.Equal((NotificationState.Sent, (short)1, $"<{notification.Id}@lab.test>"), (sent.State, sent.Attempts, sent.MessageId));
        var (subject, body) = smtp.Decoded();
        Assert.Equal("[HomeOps] Incident ouvert : Nextcloud (Accueil)", subject);
        Assert.Contains("Instance : Homelab", body);
        Assert.Contains("Événement : Incident ouvert : panne confirmée", body);
        Assert.Contains("Date : 02/12/2026 08:59 (Europe/Paris)", body);
        Assert.Contains($"https://homeops.lan/incidents/{notification.IncidentId}", body);
        Assert.DoesNotContain("192.0.2.10", body);
    }

    [Fact]
    public async Task A_recovery_during_the_opening_send_waits_for_it_and_still_announces_the_recovery()
    {
        var now = DateTimeOffset.UtcNow;
        var (lab, notification) = await LabAsync(now);
        await using var _ = lab;
        Task? recovery = null;
        // Rétablissement appliqué pendant la session SMTP de l'ouverture, avant l'accusé du relais.
        var smtp = new FakeSmtp
        {
            Reply = line =>
            {
                if (line == "DATA")
                    recovery ??= Task.Run(async () =>
                    {
                        await using var db = lab.Db();
                        await using var tx = await db.Database.BeginTransactionAsync();
                        var incident = await db.Incidents.SingleAsync(i => i.Id == notification.IncidentId);
                        (incident.Status, incident.ResolvedAt) = (IncidentStatus.Resolved, now);
                        await db.NotifyResolvedAsync(incident, ServiceMode.Normal, now, CancellationToken.None);
                        await db.SaveChangesAsync();
                        await tx.CommitAsync();
                    });
                return null;
            },
            AfterDataDelay = TimeSpan.FromMilliseconds(500),
        };
        await using var server = new LocalServer(smtp.HandleAsync);

        await lab.Sender(Relay(server.Port), now).SendDueAsync(Ct);
        await recovery!;

        await using var check = lab.Db();
        var states = await check.Notifications.AsNoTracking().OrderBy(n => n.Type).Select(n => new { n.Type, n.State }).ToListAsync(Ct);
        Assert.Equal([(NotificationType.IncidentOpened, NotificationState.Sent), (NotificationType.IncidentResolved, NotificationState.Pending)],
            states.Select(s => (s.Type, s.State)));
    }

    [Theory]
    [InlineData(null, NotificationState.Sent)]
    [InlineData("550 5.1.1 inconnu", NotificationState.Unknown)]
    public async Task An_uncertain_send_is_retried_and_never_ends_as_a_failure(string? secondReply, NotificationState final)
    {
        var now = new DateTimeOffset(2026, 12, 2, 8, 0, 0, TimeSpan.Zero);
        var (lab, _) = await LabAsync(now);
        await using var _ = lab;
        var cut = new FakeSmtp { AfterData = "CLOSE" };
        await using var cutServer = new LocalServer(cut.HandleAsync);

        await lab.Sender(Relay(cutServer.Port), now).SendDueAsync(Ct);
        var retried = await ReloadAsync(lab);
        Assert.Equal((NotificationState.Pending, Outbox.Uncertain, now.AddMinutes(1)), (retried.State, retried.LastError, retried.NextAttemptAt));

        var second = new FakeSmtp { Reply = line => line.StartsWith("RCPT") ? secondReply : null };
        await using var secondServer = new LocalServer(second.HandleAsync);
        await lab.Sender(Relay(secondServer.Port), now.AddMinutes(1)).SendDueAsync(Ct);

        var done = await ReloadAsync(lab);
        Assert.Equal((final, (short)2), (done.State, done.Attempts));
    }

    [Fact]
    public async Task A_mail_maybe_sent_ends_unknown_when_its_service_enters_maintenance_or_it_expires()
    {
        var now = new DateTimeOffset(2026, 12, 2, 8, 0, 0, TimeSpan.Zero);
        var cut = new FakeSmtp { AfterData = "CLOSE" };
        await using var server = new LocalServer(cut.HandleAsync);

        var (maintenance, _) = await LabAsync(now);
        await using var _ = maintenance;
        await maintenance.Sender(Relay(server.Port), now).SendDueAsync(Ct);
        await using (var db = maintenance.Db())
            await db.Services.ExecuteUpdateAsync(u => u.SetProperty(s => s.Mode, ServiceMode.Maintenance), Ct);
        await maintenance.Sender(Relay(server.Port), now.AddMinutes(1)).SendDueAsync(Ct);
        Assert.Equal((NotificationState.Unknown, Outbox.Uncertain), ((await ReloadAsync(maintenance)).State, (await ReloadAsync(maintenance)).LastError));

        var (expired, _) = await LabAsync(now);
        await using var __ = expired;
        await expired.Sender(Relay(server.Port), now).SendDueAsync(Ct);
        await expired.Sender(Relay(server.Port), now.AddMinutes(15)).SendDueAsync(Ct);
        Assert.Equal(NotificationState.Unknown, (await ReloadAsync(expired)).State);
    }

    [Fact]
    public async Task A_temporary_refusal_is_retried_after_one_minute_and_abandoned_after_fifteen()
    {
        var now = new DateTimeOffset(2026, 12, 2, 8, 0, 0, TimeSpan.Zero);
        var (lab, _) = await LabAsync(now);
        await using var _ = lab;
        var smtp = new FakeSmtp { Reply = line => line.StartsWith("MAIL") ? "421 4.7.0 indisponible" : null };
        await using var server = new LocalServer(smtp.HandleAsync);

        await lab.Sender(Relay(server.Port), now).SendDueAsync(Ct);
        var retried = await ReloadAsync(lab);
        Assert.Equal((NotificationState.Pending, (short)1, now.AddMinutes(1), "SMTP_421"), (retried.State, retried.Attempts, retried.NextAttemptAt, retried.LastError));

        await lab.Sender(Relay(server.Port), now.AddMinutes(15)).SendDueAsync(Ct);
        // Abandon à 15 minutes : la dernière cause connue reste lisible.
        Assert.Equal((NotificationState.Failed, "SMTP_421"), ((await ReloadAsync(lab)).State, (await ReloadAsync(lab)).LastError));
    }

    [Fact]
    public async Task A_mail_whose_service_entered_maintenance_is_canceled_and_an_unconfigured_relay_fails()
    {
        var now = DateTimeOffset.UtcNow;
        var (lab, _) = await LabAsync(now, ServiceMode.Maintenance);
        await using var _ = lab;
        var smtp = new FakeSmtp();
        await using var server = new LocalServer(smtp.HandleAsync);

        await lab.Sender(Relay(server.Port), now).SendDueAsync(Ct);

        Assert.Equal(NotificationState.Canceled, (await ReloadAsync(lab)).State);
        Assert.Equal(0, server.Connections);
        var (unconfigured, _) = await LabAsync(now);
        await using var __ = unconfigured;
        await unconfigured.Sender(new SmtpSettings(null, 587, SmtpMode.StartTls, null, null, null, null, "HomeOps"), now).SendDueAsync(Ct);
        Assert.Equal((NotificationState.Failed, "SMTP_NOT_CONFIGURED"), ((await ReloadAsync(unconfigured)).State, (await ReloadAsync(unconfigured)).LastError));
    }

    [Fact]
    public async Task No_mail_leaves_in_recovery_mode_until_it_is_lifted()
    {
        var now = DateTimeOffset.UtcNow;
        var (lab, _) = await LabAsync(now);
        await using var _ = lab;
        var smtp = new FakeSmtp();
        await using var server = new LocalServer(smtp.HandleAsync);
        await using var db = lab.Db();
        await db.InstanceSettings.ExecuteUpdateAsync(u => u.SetProperty(s => s.RecoverySince, now.AddMinutes(-1)), Ct);

        await lab.Sender(Relay(server.Port), now).SendDueAsync(Ct);
        Assert.Equal((NotificationState.Pending, 0), ((await ReloadAsync(lab)).State, server.Connections)); // REQ-OPS04

        await db.InstanceSettings.ExecuteUpdateAsync(u => u.SetProperty(s => s.RecoverySince, (DateTimeOffset?)null), Ct);
        await lab.Sender(Relay(server.Port), now).SendDueAsync(Ct);
        Assert.Equal(NotificationState.Sent, (await ReloadAsync(lab)).State);
    }
}
