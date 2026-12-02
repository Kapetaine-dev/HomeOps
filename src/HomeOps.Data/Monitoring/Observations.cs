using Microsoft.EntityFrameworkCore;

namespace HomeOps.Data.Monitoring;

public static class Incidents
{
    /// <summary>Incident ouvert ou pris en charge : au plus un par sonde (ix_incident_active).</summary>
    public static IQueryable<Incident> Active(this IQueryable<Incident> incidents) =>
        incidents.Where(i => i.Status == IncidentStatus.Open || i.Status == IncidentStatus.Acknowledged);
}

/// <summary>
/// Intégration d'un résultat dans l'état de sa sonde (spec §7.3, §8.1, §8.2, FIG11). Tout écrivain de l'état ou des incidents
/// verrouille dans cet ordre : service, sonde, état, puis incident ; le Web suit le même ordre (remplacement, retrait,
/// acquittement, changement de mode).
/// </summary>
public static class Observations
{
    /// <summary>Verrouille le service (partagé, contre un changement de mode) puis la sonde ; null si elle a disparu.</summary>
    public static async Task<(Probe Probe, Service Service)?> LockAsync(this HomeOpsDbContext db, Guid probeId, CancellationToken ct)
    {
        await db.Database.ExecuteSqlInterpolatedAsync(
            $"SELECT 1 FROM service WHERE id = (SELECT service_id FROM probe WHERE id = {probeId}) FOR SHARE", ct);
        var probe = await db.Probes.FromSqlInterpolated($"SELECT * FROM probe WHERE id = {probeId} FOR UPDATE").AsNoTracking().SingleOrDefaultAsync(ct);
        if (probe is null)
            return null;
        return (probe, await db.Services.AsNoTracking().SingleAsync(s => s.Id == probe.ServiceId, ct));
    }

    /// <summary>
    /// Applique un résultat déjà ajouté au contexte, sous les verrous de <see cref="LockAsync"/>. Il ne décide que s'il porte
    /// la révision de sonde et de mode courantes (DEC07, REQ-P10), en NORMAL ou en MAINTENANCE, hors erreur interne
    /// (REQ-I01, REQ-P09). Une sonde TLS suit les épisodes de certificat du §9, pas la disponibilité (§8.3). Au seuil d'échecs,
    /// un incident s'ouvre en NORMAL seulement, avec son courriel dans la même transaction ; au seuil de réussites, il est
    /// rétabli, même en maintenance (REQ-I02, REQ-I03, REQ-I06, REQ-N01).
    /// </summary>
    public static async Task ApplyAsync(this HomeOpsDbContext db, Probe probe, Service service, ProbeResult result, CancellationToken ct)
    {
        if (probe.RetiredAt is not null || result.Outcome == ProbeOutcome.ErrorInternal || service.Mode == ServiceMode.Suspended
            || result.ProbeRevision != probe.Revision || result.ModeRevision != service.ModeRevision)
            return;
        var state = await db.ProbeStates.SingleAsync(s => s.ProbeId == probe.Id, ct);
        state.LastAppliedResultId = result.Id;
        if (probe.Type == ProbeType.Tls)
        {
            await db.ApplyCertificateAsync(probe, service, state, result, ct);
            return;
        }
        var incident = await db.Incidents.Active().SingleOrDefaultAsync(i => i.ProbeId == probe.Id, ct);
        if (result.Outcome == ProbeOutcome.Fail)
        {
            (state.FailStreak, state.SuccessStreak) = (state.FailStreak + 1, 0);
            state.FirstFailureAt ??= result.StartedAt;
            if (state.FailStreak < probe.FailThreshold)
                return;
            state.HealthState = HealthState.Down;
            if (incident is not null || service.Mode != ServiceMode.Normal)
                return;
            incident = new Incident
            {
                Id = Guid.CreateVersion7(), ProbeId = probe.Id, ProbeRevision = probe.Revision, Status = IncidentStatus.Open,
                TargetSnapshot = ProbeTargets.Display(probe.Target, probe.Port), TypeSnapshot = probe.Type,
                FirstFailureAt = state.FirstFailureAt.Value, OpenedAt = result.ObservedAt,
            };
            db.Incidents.Add(incident);
            await db.EnqueueAsync(NotificationType.IncidentOpened, $"incident-opened:{incident.Id}", result.ObservedAt, ct, incidentId: incident.Id);
            return;
        }
        (state.FailStreak, state.SuccessStreak, state.FirstFailureAt) = (0, state.SuccessStreak + 1, null);
        // Une panne confirmée (incident, ou seuil atteint en maintenance) ne se lève qu'au seuil de réussites.
        if (state.SuccessStreak < probe.SuccessThreshold && (incident is not null || state.HealthState == HealthState.Down))
            return;
        state.HealthState = HealthState.Up;
        if (incident is null)
            return;
        (incident.Status, incident.ResolvedAt) = (IncidentStatus.Resolved, result.ObservedAt);
        await db.NotifyResolvedAsync(incident, service.Mode, result.ObservedAt, ct);
    }

    /// <summary>
    /// Épisode de certificat (DEC08, REQ-N05) : il commence au premier relevé dont la validité restante est sous le seuil
    /// (durée exacte), avec une seule alerte, envoyée en NORMAL ; en maintenance, il est observé sans être marqué notifié.
    /// Un certificat expiré ou remplacé par un autre encore sous le seuil y reste ; seul un certificat différent au-dessus
    /// du seuil le termine. Une négociation ratée ne fabrique aucune date (spec §9).
    /// </summary>
    private static async Task ApplyCertificateAsync(this HomeOpsDbContext db, Probe probe, Service service, ProbeState state, ProbeResult result,
        CancellationToken ct)
    {
        if (result.TlsNotAfter is not { } notAfter)
            return;
        var below = notAfter - result.ObservedAt < TimeSpan.FromDays(await db.InstanceSettings.Select(s => s.TlsWarningDays).SingleAsync(ct));
        if (state.TlsEpisodeFingerprint is null)
        {
            if (!below)
                return;
            (state.TlsEpisodeFingerprint, state.TlsEpisodeStartedAt, state.TlsNotifiedAt) = (result.Fingerprint, result.ObservedAt, null);
        }
        else if (!below && result.Fingerprint != state.TlsEpisodeFingerprint)
        {
            (state.TlsEpisodeFingerprint, state.TlsEpisodeStartedAt, state.TlsNotifiedAt) = (null, null, null);
            return;
        }
        if (!below || state.TlsNotifiedAt is not null || service.Mode != ServiceMode.Normal)
            return;
        state.TlsNotifiedAt = result.ObservedAt;
        await db.EnqueueAsync(NotificationType.TlsWarning, $"tls-warning:{probe.Id}:{state.TlsEpisodeStartedAt!.Value.UtcTicks}", result.ObservedAt, ct,
            probeId: probe.Id);
    }
}
