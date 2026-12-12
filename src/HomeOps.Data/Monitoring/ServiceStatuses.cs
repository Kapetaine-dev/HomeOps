using Microsoft.EntityFrameworkCore;

namespace HomeOps.Data.Monitoring;

public enum Availability { Available, Unavailable, Unknown }

/// <summary>
/// Disponibilité affichée d'un service et sa raison, avec l'horodatage de l'observation la plus ancienne qui la fonde
/// (REQ-U02). Le mode s'affiche à part, en priorité, sans masquer les incidents (spec §8.3, REQ-I09).
/// </summary>
public sealed record ServiceStatus(Availability Availability, string Reason, DateTimeOffset? ObservedAt, DateTimeOffset? CertificateExpiresAt = null,
    bool CertificateExpired = false);

public static class ServiceStatuses
{
    /// <summary>Périmée si maintenant − observation &gt; 2 × intervalle + délai ; à égalité, encore fraîche (spec §7.4).</summary>
    public static bool IsStale(DateTimeOffset observedAt, int intervalSeconds, int timeoutSeconds, DateTimeOffset now) =>
        now - observedAt > TimeSpan.FromSeconds(2 * intervalSeconds + timeoutSeconds);

    /// <summary>
    /// État des services (spec §8.3) en deux requêtes : incident actif, INDISPONIBLE ; sinon, sonde HTTP/TCP absente, sans
    /// observation de sa révision courante, périmée ou en échec, INCONNU ; sinon DISPONIBLE. Seuls comptent les résultats
    /// appliqués : une observation non décisionnelle ne change pas l'état.
    /// </summary>
    public static async Task<Dictionary<Guid, ServiceStatus>> StatusesAsync(this HomeOpsDbContext db, IReadOnlyCollection<Guid> serviceIds,
        DateTimeOffset now, CancellationToken ct)
    {
        var probes = await (
            from p in db.Probes
            where serviceIds.Contains(p.ServiceId) && p.RetiredAt == null && p.Type != ProbeType.Tls
            join s in db.ProbeStates on p.Id equals s.ProbeId
            from r in db.ProbeResults.Where(r => r.Id == s.LastAppliedResultId && r.ProbeRevision == p.Revision).DefaultIfEmpty()
            select new
            {
                p.ServiceId, p.IntervalSeconds, p.TimeoutSeconds, s.HealthState, Outcome = (ProbeOutcome?)r.Outcome,
                ObservedAt = (DateTimeOffset?)r.ObservedAt, Incident = db.Incidents.Active().Any(i => i.ProbeId == p.Id),
                // Dernier résultat purgé (§13.3) : un état déjà établi est périmé, pas en attente d'une première observation.
                Purged = s.LastAppliedResultId == null && s.HealthState != HealthState.Unknown,
            }).ToListAsync(ct);
        // Avertissement TLS (REQ-I09) : sondes TLS en épisode, avec la fin de validité du dernier certificat relevé.
        var certificates = await (
            from p in db.Probes
            where serviceIds.Contains(p.ServiceId) && p.RetiredAt == null && p.Type == ProbeType.Tls
            join s in db.ProbeStates on p.Id equals s.ProbeId
            where s.TlsEpisodeStartedAt != null
            select new
            {
                p.ServiceId,
                NotAfter = db.ProbeResults.Where(r => r.ProbeId == p.Id && r.ProbeRevision == p.Revision && r.TlsNotAfter != null)
                    .OrderByDescending(r => r.ObservedAt).Select(r => r.TlsNotAfter).FirstOrDefault(),
            }).ToListAsync(ct);

        return serviceIds.ToDictionary(id => id, id =>
        {
            var expires = certificates.Where(c => c.ServiceId == id).Min(c => c.NotAfter);
            return Status(id) with { CertificateExpiresAt = expires, CertificateExpired = expires <= now };
        });

        ServiceStatus Status(Guid id)
        {
            var own = probes.Where(p => p.ServiceId == id)
                .Select(p => (p.Outcome, p.ObservedAt, p.HealthState, p.Incident, p.Purged,
                    Fresh: p.ObservedAt is { } at && !IsStale(at, p.IntervalSeconds, p.TimeoutSeconds, now)))
                .ToList();
            var observedAt = own.Min(p => p.ObservedAt);
            if (own.Where(p => p.Incident).ToList() is { Count: > 0 } incidents)
                return new ServiceStatus(Availability.Unavailable, incidents.All(p => p.Fresh)
                    ? incidents.Count == 1 ? "Incident en cours" : $"{incidents.Count} incidents en cours"
                    : "Dernière panne confirmée, données périmées", observedAt);
            var reason = own.Count == 0 ? "Aucune sonde de disponibilité"
                : own.Any(p => p.ObservedAt is null && !p.Purged) ? "En attente d'une observation"
                : own.Any(p => !p.Fresh) ? "Données périmées"
                : own.Any(p => p.HealthState == HealthState.Down) ? "Panne confirmée pendant la maintenance, sans incident"
                : own.Any(p => p.Outcome == ProbeOutcome.Fail) ? "Échec à confirmer"
                : null;
            return new ServiceStatus(reason is null ? Availability.Available : Availability.Unknown, reason ?? "Toutes les sondes répondent", observedAt);
        }
    }
}
