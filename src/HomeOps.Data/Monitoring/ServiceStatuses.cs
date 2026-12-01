using Microsoft.EntityFrameworkCore;

namespace HomeOps.Data.Monitoring;

public enum Availability { Available, Unavailable, Unknown }

/// <summary>
/// Disponibilité affichée d'un service et sa raison, avec l'horodatage de l'observation la plus ancienne qui la fonde
/// (REQ-U02). Le mode s'affiche à part, en priorité, sans masquer les incidents (spec §8.3, REQ-I09).
/// </summary>
public sealed record ServiceStatus(Availability Availability, string Reason, DateTimeOffset? ObservedAt, int ActiveIncidents);

public static class ServiceStatuses
{
    /// <summary>Périmée si maintenant − observation &gt; 2 × intervalle + délai ; à égalité, encore fraîche (spec §7.4).</summary>
    public static bool IsStale(DateTimeOffset observedAt, int intervalSeconds, int timeoutSeconds, DateTimeOffset now) =>
        now - observedAt > TimeSpan.FromSeconds(2 * intervalSeconds + timeoutSeconds);

    /// <summary>
    /// État des services (spec §8.3) en deux requêtes : incident actif, INDISPONIBLE ; sinon, sonde HTTP/TCP absente, sans
    /// observation de sa révision courante, périmée ou en échec non confirmé, INCONNU ; sinon DISPONIBLE. Seuls comptent
    /// les résultats appliqués : une observation non décisionnelle ne change pas l'état.
    /// </summary>
    public static async Task<Dictionary<Guid, ServiceStatus>> StatusesAsync(this HomeOpsDbContext db, IReadOnlyCollection<Guid> serviceIds,
        DateTimeOffset now, CancellationToken ct)
    {
        var probes = await (
            from p in db.Probes
            where serviceIds.Contains(p.ServiceId) && p.RetiredAt == null && p.Type != ProbeType.Tls
            join s in db.ProbeStates on p.Id equals s.ProbeId
            from r in db.ProbeResults.Where(r => r.Id == s.LastAppliedResultId && r.ProbeRevision == p.Revision).DefaultIfEmpty()
            select new { p.ServiceId, p.IntervalSeconds, p.TimeoutSeconds, Outcome = (ProbeOutcome?)r.Outcome, ObservedAt = (DateTimeOffset?)r.ObservedAt })
            .ToListAsync(ct);
        var incidents = await (
            from i in db.Incidents
            join p in db.Probes on i.ProbeId equals p.Id
            where serviceIds.Contains(p.ServiceId) && (i.Status == IncidentStatus.Open || i.Status == IncidentStatus.Acknowledged)
            group i by p.ServiceId into g
            select new { ServiceId = g.Key, Count = g.Count() }).ToDictionaryAsync(g => g.ServiceId, g => g.Count, ct);

        return serviceIds.ToDictionary(id => id, id =>
        {
            var own = probes.Where(p => p.ServiceId == id).ToList();
            var observed = own.Where(p => p.ObservedAt is not null).Select(p => p.ObservedAt!.Value).DefaultIfEmpty().Min();
            DateTimeOffset? at = observed == default ? null : observed;
            var stale = own.Any(p => p.ObservedAt is not { } o || IsStale(o, p.IntervalSeconds, p.TimeoutSeconds, now));
            if (incidents.GetValueOrDefault(id) is var count and > 0)
                return new ServiceStatus(Availability.Unavailable,
                    stale ? "Dernière panne confirmée, données périmées" : count == 1 ? "Incident en cours" : $"{count} incidents en cours", at, count);
            var reason = own.Count == 0 ? "Aucune sonde de disponibilité"
                : own.Any(p => p.Outcome == ProbeOutcome.Fail) ? "Échec à confirmer"
                : own.Any(p => p.ObservedAt is null) ? "En attente d'une observation"
                : stale ? "Données périmées"
                : null;
            return reason is null
                ? new ServiceStatus(Availability.Available, "Toutes les sondes répondent", at, 0)
                : new ServiceStatus(Availability.Unknown, reason, at, 0);
        });
    }
}
