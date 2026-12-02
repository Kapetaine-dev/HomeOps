using Microsoft.EntityFrameworkCore;

namespace HomeOps.Data.Monitoring;

/// <summary>
/// Outbox des courriels (spec §9, DEC11) : un événement logique par destinataire et type (index unique sur la clé
/// d'événement), une tentative immédiate puis après 1 et 5 minutes, abandon à 15 minutes au plus tard. Une tentative
/// incertaine (relais coupé après les données) est relancée, doublon possible ; elle ne finit jamais en échec, puisque le
/// message a pu partir : l'incertitude est gardée dans last_error jusqu'à un envoi réussi.
/// </summary>
public static class Outbox
{
    public const string Uncertain = "SMTP_UNCERTAIN";

    /// <summary>État d'un courriel arrêté sans envoi réussi : UNKNOWN s'il a pu partir, sinon l'état prévu (échec, annulation).</summary>
    public static NotificationState Abandoned(string? lastError, NotificationState otherwise) =>
        lastError == Uncertain ? NotificationState.Unknown : otherwise;
    public const int MaxAttempts = 3;
    public static readonly TimeSpan[] RetryDelays = [TimeSpan.FromMinutes(1), TimeSpan.FromMinutes(5)];
    public static readonly TimeSpan GiveUpAfter = TimeSpan.FromMinutes(15);
    public static readonly TimeSpan TestSpacing = TimeSpan.FromMinutes(1);

    /// <summary>Met un courriel en file pour le destinataire de l'instance, dans la transaction de l'événement ; sans destinataire, rien.</summary>
    public static async Task EnqueueAsync(this HomeOpsDbContext db, NotificationType type, string eventKey, DateTimeOffset now,
        CancellationToken ct, Guid? probeId = null, Guid? incidentId = null)
    {
        if (await db.InstanceSettings.Select(s => s.NotificationEmail).SingleAsync(ct) is not { } recipient)
            return;
        db.Notifications.Add(new Notification
        {
            Id = Guid.CreateVersion7(), EventKey = eventKey, Recipient = recipient, Type = type, ProbeId = probeId, IncidentId = incidentId,
            State = NotificationState.Pending, NextAttemptAt = now, CreatedAt = now,
        });
    }

    /// <summary>
    /// Indisponibilité des courriels (REQ-N06, spec §19.1) : un message en échec ou au résultat incertain depuis 24 h, ou en
    /// attente depuis plus de 15 minutes, sans envoi réussi depuis. Elle s'affiche dans Réglages et la vue d'ensemble, sans
    /// toucher à la disponibilité.
    /// </summary>
    public static async Task<bool> IsFailingAsync(this HomeOpsDbContext db, DateTimeOffset now, CancellationToken ct)
    {
        var (day, stale) = (now.AddDays(-1), now - GiveUpAfter);
        var failure = await db.Notifications.Where(n => ((n.State == NotificationState.Failed || n.State == NotificationState.Unknown) && n.CreatedAt > day)
            || (n.State == NotificationState.Pending && n.CreatedAt < stale)).MaxAsync(n => (DateTimeOffset?)n.CreatedAt, ct);
        return failure is not null && !await db.Notifications.AnyAsync(n => n.State == NotificationState.Sent && n.CreatedAt > failure, ct);
    }

    /// <summary>
    /// Incident rétabli : un courriel d'ouverture encore en attente et jamais accepté est annulé, et le rétablissement n'est
    /// pas expédié seul. Une ouverture en attente après une tentative incertaine a pu partir : ses relances s'arrêtent en
    /// UNKNOWN. Une ouverture SENT ou UNKNOWN rend le rétablissement éligible, en NORMAL seulement (spec §9).
    /// </summary>
    public static async Task NotifyResolvedAsync(this HomeOpsDbContext db, Incident incident, ServiceMode mode, DateTimeOffset now, CancellationToken ct)
    {
        // Verrou : une tentative d'envoi en cours décide d'abord de l'état de l'ouverture (SENT, UNKNOWN ou relance).
        var openings = await db.Notifications.FromSqlInterpolated(
            $"SELECT * FROM notification_outbox WHERE incident_id = {incident.Id} AND type = 'INCIDENT_OPENED' FOR UPDATE").ToListAsync(ct);
        foreach (var pending in openings.Where(n => n.State == NotificationState.Pending))
            pending.State = Abandoned(pending.LastError, NotificationState.Canceled);
        if (mode == ServiceMode.Normal && openings.Any(n => n.State is NotificationState.Sent or NotificationState.Unknown))
            await db.EnqueueAsync(NotificationType.IncidentResolved, $"incident-resolved:{incident.Id}", now, ct, incidentId: incident.Id);
    }
}
