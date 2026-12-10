using Microsoft.EntityFrameworkCore;

namespace HomeOps.Data.Monitoring;

/// <summary>Contrôle récent d'un service : sa durée et son issue.</summary>
public readonly record struct Beat(int DurationMs, ProbeOutcome Outcome);

/// <summary>Pouls des services (design « Organique ») : les derniers contrôles réels, jamais des valeurs simulées.</summary>
public static class Pulses
{
    /// <summary>Contrôles retenus par service.</summary>
    public const int Count = 30;

    /// <summary>
    /// Derniers contrôles des sondes en service sur 24 heures, toutes sondes du service confondues, du plus ancien au plus
    /// récent ; une sonde retirée n'y figure plus.
    /// </summary>
    public static async Task<IReadOnlyDictionary<Guid, IReadOnlyList<Beat>>> PulsesAsync(this HomeOpsDbContext db,
        IReadOnlyCollection<Guid> serviceIds, DateTimeOffset now, CancellationToken ct)
    {
        var since = now.AddDays(-1);
        var rows = await (
            from p in db.Probes.AsNoTracking()
            where serviceIds.Contains(p.ServiceId) && p.RetiredAt == null
            from r in db.ProbeResults.Where(r => r.ProbeId == p.Id && r.ObservedAt > since)
                .OrderByDescending(r => r.ObservedAt).Take(Count)
            select new { p.ServiceId, r.ObservedAt, r.DurationMs, r.Outcome }).ToListAsync(ct);
        return serviceIds.ToDictionary(id => id, IReadOnlyList<Beat> (id) => [.. rows.Where(r => r.ServiceId == id)
            .OrderByDescending(r => r.ObservedAt).Take(Count).Reverse().Select(r => new Beat(r.DurationMs, r.Outcome))]);
    }
}
