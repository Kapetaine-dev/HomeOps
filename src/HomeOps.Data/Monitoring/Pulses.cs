using Microsoft.EntityFrameworkCore;

namespace HomeOps.Data.Monitoring;

/// <summary>Contrôle récent d'un service : son heure, sa durée et son issue.</summary>
public readonly record struct Beat(DateTimeOffset ObservedAt, int DurationMs, ProbeOutcome Outcome);

/// <summary>Contrôle lu pour un service, avant la fusion de ses sondes.</summary>
public sealed record ServiceBeat(Guid ServiceId, DateTimeOffset ObservedAt, int DurationMs, ProbeOutcome Outcome);

/// <summary>Pouls des services (design « Organique ») : les derniers contrôles réels, jamais des valeurs simulées.</summary>
public static class Pulses
{
    /// <summary>Contrôles retenus par service.</summary>
    public const int Count = 30;

    /// <summary>
    /// Derniers contrôles des sondes de disponibilité en service (HTTP et TCP, comme l'état du service, spec §8.3) depuis
    /// <paramref name="since"/>, au plus <see cref="Count"/> par sonde : jointure latérale servie par l'index (probe_id, observed_at).
    /// </summary>
    public static IQueryable<ServiceBeat> Recent(this HomeOpsDbContext db, IReadOnlyCollection<Guid> serviceIds, DateTimeOffset since) =>
        from p in db.Probes.AsNoTracking()
        where serviceIds.Contains(p.ServiceId) && p.RetiredAt == null && p.Type != ProbeType.Tls
        from b in db.ProbeResults.Where(r => r.ProbeId == p.Id && r.ObservedAt > since)
            .OrderByDescending(r => r.ObservedAt).Take(Count)
            .Select(r => new ServiceBeat(p.ServiceId, r.ObservedAt, r.DurationMs, r.Outcome))
        select b;

    /// <summary>Pouls de chaque service sur 24 heures : sondes fusionnées, les <see cref="Count"/> plus récents, du plus ancien au plus récent.</summary>
    public static async Task<IReadOnlyDictionary<Guid, IReadOnlyList<Beat>>> PulsesAsync(this HomeOpsDbContext db,
        IReadOnlyCollection<Guid> serviceIds, DateTimeOffset now, CancellationToken ct)
    {
        var rows = await db.Recent(serviceIds, now.AddDays(-1)).ToListAsync(ct);
        return serviceIds.ToDictionary(id => id, IReadOnlyList<Beat> (id) => [.. rows.Where(r => r.ServiceId == id)
            .OrderByDescending(r => r.ObservedAt).Take(Count).Reverse().Select(r => new Beat(r.ObservedAt, r.DurationMs, r.Outcome))]);
    }
}
