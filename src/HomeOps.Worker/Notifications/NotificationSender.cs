using HomeOps.Data;
using HomeOps.Data.Monitoring;
using Microsoft.EntityFrameworkCore;

namespace HomeOps.Worker.Notifications;

/// <summary>
/// Expédition de l'outbox (REQ-N02, DEC11), à part des sondes qu'elle ne bloque jamais. Un courriel dont le contexte est
/// devenu obsolète est annulé : mode protégé avant envoi, incident déjà terminé, épisode TLS clos (spec §9). Il contient
/// instance, service, sonde, événement, date avec fuseau et lien vers HomeOps, sans cible, secret ni note (REQ-N03).
/// </summary>
public sealed class NotificationSender(IServiceScopeFactory scopes, SmtpMailer mailer, SmtpSettings settings, TimeProvider clock,
    ILogger<NotificationSender> logger) : BackgroundService
{
    private static readonly TimeSpan Period = TimeSpan.FromSeconds(5);

    private sealed record Content(string Subject, string Body);

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(Period, clock);
        var failing = false;
        do
        {
            try
            {
                await SendDueAsync(stoppingToken);
                failing = false;
            }
            catch (Exception e) when (!stoppingToken.IsCancellationRequested)
            {
                if (!failing)
                    logger.LogError(e, "Expédition des courriels interrompue : nouvel essai au prochain cycle.");
                failing = true;
            }
        } while (await timer.WaitForNextTickAsync(stoppingToken));
    }

    /// <summary>Traite les courriels dus, les plus anciens d'abord ; aucun en mode de récupération (REQ-OPS04).</summary>
    internal async Task SendDueAsync(CancellationToken ct)
    {
        await using var scope = scopes.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<HomeOpsDbContext>();
        if (!await db.SchemaIsCurrentAsync(ct) || await db.RecoverySinceAsync(ct) is not null)
            return;
        var now = clock.GetUtcNow();
        var due = await db.Notifications.Where(n => n.State == NotificationState.Pending && n.NextAttemptAt <= now)
            .OrderBy(n => n.CreatedAt).Take(10).Select(n => n.Id).ToListAsync(ct);
        foreach (var id in due)
            await DeliverAsync(db, id, ct);
    }

    /// <summary>
    /// Une tentative, ligne verrouillée de bout en bout : une annulation concurrente (rétablissement, remplacement) attend
    /// son issue au lieu d'être écrasée, et une ligne annulée entre-temps n'est pas envoyée.
    /// </summary>
    private async Task DeliverAsync(HomeOpsDbContext db, Guid id, CancellationToken ct)
    {
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        var notification = await db.Notifications.FromSqlInterpolated($"SELECT * FROM notification_outbox WHERE id = {id} FOR UPDATE")
            .SingleOrDefaultAsync(ct);
        if (notification is not { State: NotificationState.Pending })
            return;
        var now = clock.GetUtcNow();
        if (now - notification.CreatedAt >= Outbox.GiveUpAfter)
            (notification.State, notification.LastError) = (Outbox.Abandoned(notification.LastError, NotificationState.Failed), notification.LastError ?? "EXPIRED");
        else if (!settings.Configured)
            (notification.State, notification.LastError) = (Outbox.Abandoned(notification.LastError, NotificationState.Failed),
                notification.LastError == Outbox.Uncertain ? Outbox.Uncertain : "SMTP_NOT_CONFIGURED");
        else if (await ContentAsync(db, notification, ct) is not { } content)
        {
            notification.State = Outbox.Abandoned(notification.LastError, NotificationState.Canceled);
            // Avertissement TLS jamais parti (mode protégé) : l'épisode redevient notifiable au premier contrôle normal (spec §9).
            if (notification is { Type: NotificationType.TlsWarning, State: NotificationState.Canceled })
                await db.ProbeStates.Where(s => s.ProbeId == notification.ProbeId)
                    .ExecuteUpdateAsync(u => u.SetProperty(s => s.TlsNotifiedAt, (DateTimeOffset?)null), ct);
        }
        else
        {
            notification.MessageId = $"<{notification.Id}@{settings.Domain}>";
            var delivery = await mailer.SendAsync(new Mail(notification.Recipient, content.Subject, content.Body, notification.MessageId, now), ct);
            notification.Attempts++;
            // Incertitude gardée jusqu'à un envoi réussi : une tentative a pu être acceptée.
            notification.LastError = delivery.Outcome != DeliveryOutcome.Sent && notification.LastError == Outbox.Uncertain ? Outbox.Uncertain : delivery.Error;
            var retryAt = notification.Attempts < Outbox.MaxAttempts ? now + Outbox.RetryDelays[notification.Attempts - 1] : (DateTimeOffset?)null;
            (notification.State, notification.NextAttemptAt) = delivery.Outcome switch
            {
                DeliveryOutcome.Sent => (NotificationState.Sent, notification.NextAttemptAt),
                DeliveryOutcome.Retry or DeliveryOutcome.Unknown when retryAt - notification.CreatedAt < Outbox.GiveUpAfter => (NotificationState.Pending, retryAt),
                _ => (Outbox.Abandoned(notification.LastError, NotificationState.Failed), notification.NextAttemptAt),
            };
            if (delivery.Outcome != DeliveryOutcome.Sent)
                logger.LogWarning("Courriel {Id} : {Error}, état {State}.", notification.Id, delivery.Error, notification.State);
        }
        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);
    }

    /// <summary>Contenu du courriel, ou null si son contexte est devenu obsolète.</summary>
    private async Task<Content?> ContentAsync(HomeOpsDbContext db, Notification notification, CancellationToken ct)
    {
        var zone = await db.ZoneAsync(ct);
        string Local(DateTimeOffset at) => $"{TimeZoneInfo.ConvertTime(at, zone):dd/MM/yyyy HH:mm} ({zone.Id})";
        string Link(string path) => new Uri(settings.PublicBaseUrl!, path).ToString();
        string Body(string service, string probe, string evt, DateTimeOffset at, string path) =>
            $"Instance : {settings.InstanceName}\nService : {service}\nSonde : {probe}\nÉvénement : {evt}\nDate : {Local(at)}\n\nDétail : {Link(path)}\n";

        if (notification.Type == NotificationType.Test)
            return new Content($"[HomeOps] TEST : courriel de test de {settings.InstanceName}",
                $"TEST : ce courriel vérifie la configuration des alertes de HomeOps.\n\nInstance : {settings.InstanceName}\nDate : {Local(notification.CreatedAt)}\n\nRéglages : {Link("/settings")}\n");

        if (notification.Type == NotificationType.TlsWarning)
        {
            var tls = await (from p in db.Probes
                             join s in db.Services on p.ServiceId equals s.Id
                             join st in db.ProbeStates on p.Id equals st.ProbeId
                             where p.Id == notification.ProbeId
                             select new
                             {
                                 Service = s, Probe = p.Name, st.TlsEpisodeStartedAt,
                                 NotAfter = db.ProbeResults.Where(r => r.ProbeId == p.Id && r.ProbeRevision == p.Revision && r.TlsNotAfter != null)
                                     .OrderByDescending(r => r.ObservedAt).Select(r => r.TlsNotAfter).FirstOrDefault(),
                             }).SingleOrDefaultAsync(ct);
            if (tls is not { TlsEpisodeStartedAt: not null, NotAfter: { } notAfter } || tls.Service.Mode != ServiceMode.Normal)
                return null;
            var expiry = notAfter <= clock.GetUtcNow() ? $"expiré depuis le {Local(notAfter)}" : $"expire le {Local(notAfter)}";
            return new Content($"[HomeOps] Certificat TLS : {tls.Service.Name} ({tls.Probe}) {expiry}",
                Body(tls.Service.Name, tls.Probe, $"Certificat {expiry}", tls.TlsEpisodeStartedAt.Value, $"/services/{tls.Service.Id}?tab=probes"));
        }

        var row = await (from i in db.Incidents
                         join p in db.Probes on i.ProbeId equals p.Id
                         join s in db.Services on p.ServiceId equals s.Id
                         where i.Id == notification.IncidentId
                         select new { Incident = i, Service = s, Probe = p.Name }).SingleOrDefaultAsync(ct);
        var opened = notification.Type == NotificationType.IncidentOpened;
        if (row is null || row.Service.Mode != ServiceMode.Normal
            || (opened ? row.Incident.Status is not (IncidentStatus.Open or IncidentStatus.Acknowledged) : row.Incident.ResolvedAt is null))
            return null;
        return opened
            ? new Content($"[HomeOps] Incident ouvert : {row.Service.Name} ({row.Probe})",
                Body(row.Service.Name, row.Probe, "Incident ouvert : panne confirmée", row.Incident.OpenedAt, $"/incidents/{row.Incident.Id}"))
            : new Content($"[HomeOps] Rétabli : {row.Service.Name} ({row.Probe})",
                Body(row.Service.Name, row.Probe, "Rétabli : confirmé par la sonde", row.Incident.ResolvedAt!.Value, $"/incidents/{row.Incident.Id}"));
    }
}
