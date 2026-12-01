using Microsoft.EntityFrameworkCore;

namespace HomeOps.Data.Monitoring;

/// <summary>Modes de surveillance d'un service (spec §8.2, DEC06) : NORMAL, MAINTENANCE à échéance, SUSPENDED.</summary>
public static class ServiceModes
{
    public static readonly TimeSpan MinMaintenance = TimeSpan.FromMinutes(5);
    public static readonly TimeSpan MaxMaintenance = TimeSpan.FromDays(7);

    /// <summary>Service verrouillé pour un changement de mode, avant toute sonde (ordre de <see cref="Observations"/>).</summary>
    public static Task<Service?> LockServiceAsync(this HomeOpsDbContext db, Guid serviceId, CancellationToken ct) =>
        db.Services.FromSqlInterpolated($"SELECT *, xmin FROM service WHERE id = {serviceId} FOR UPDATE").SingleOrDefaultAsync(ct);

    /// <summary>
    /// Applique un mode au service verrouillé : la maintenance active se termine (à son échéance si elle est passée), une
    /// nouvelle commence au besoin. La révision de mode change, ce qui rend non décisionnels les résultats en vol ; les
    /// compteurs de toutes les sondes repartent de zéro et une nouvelle observation est planifiée dans les 10 s (REQ-I08).
    /// </summary>
    public static async Task ChangeAsync(this HomeOpsDbContext db, Service service, ServiceMode mode, DateTimeOffset now,
        CancellationToken ct, DateTimeOffset? endsAt = null, string? reason = null)
    {
        await db.Maintenances.Where(m => m.ServiceId == service.Id && m.EndedAt == null)
            .ExecuteUpdateAsync(u => u.SetProperty(m => m.EndedAt, m => m.EndsAt < now ? m.EndsAt : now), ct);
        if (mode == ServiceMode.Maintenance)
            db.Maintenances.Add(new Maintenance { Id = Guid.CreateVersion7(), ServiceId = service.Id, StartedAt = now, EndsAt = endsAt!.Value, Reason = reason });
        (service.Mode, service.ModeRevision) = (mode, service.ModeRevision + 1);
        // Sondes avant leur état : même ordre que le worker et la modification d'une sonde, sans interblocage.
        await db.Probes.Where(p => p.ServiceId == service.Id && p.RetiredAt == null)
            .ExecuteUpdateAsync(u => u.SetProperty(p => p.NextDueAt, (DateTimeOffset?)null), ct);
        await db.ProbeStates.Where(s => db.Probes.Any(p => p.Id == s.ProbeId && p.ServiceId == service.Id))
            .ExecuteUpdateAsync(u => u.SetProperty(s => s.FailStreak, 0).SetProperty(s => s.SuccessStreak, 0)
                .SetProperty(s => s.FirstFailureAt, (DateTimeOffset?)null).SetProperty(s => s.HealthState, HealthState.Unknown), ct);
    }

    /// <summary>
    /// Termine les maintenances échues et rend leurs services au mode NORMAL, compteurs à zéro (spec §8.4) : appelé par le
    /// worker avant toute détection, y compris à la reprise après un arrêt (REQ-I08). Renvoie le nombre de services repris.
    /// </summary>
    public static async Task<int> EndExpiredMaintenancesAsync(this HomeOpsDbContext db, DateTimeOffset now, CancellationToken ct)
    {
        var services = await db.Maintenances.Where(m => m.EndedAt == null && m.EndsAt <= now).Select(m => m.ServiceId).ToListAsync(ct);
        var ended = 0;
        foreach (var serviceId in services)
        {
            await using var tx = await db.Database.BeginTransactionAsync(ct);
            var service = await db.LockServiceAsync(serviceId, ct);
            if (service?.Mode != ServiceMode.Maintenance
                || !await db.Maintenances.AnyAsync(m => m.ServiceId == serviceId && m.EndedAt == null && m.EndsAt <= now, ct))
                continue;
            await db.ChangeAsync(service, ServiceMode.Normal, now, ct);
            await db.SaveChangesAsync(ct);
            await tx.CommitAsync(ct);
            ended++;
        }
        return ended;
    }
}
