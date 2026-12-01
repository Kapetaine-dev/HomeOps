using Microsoft.EntityFrameworkCore;

namespace HomeOps.Data;

/// <summary>Fuseau de l'instance (Réglages) : affichage des dates ; les données restent en UTC.</summary>
public static class InstanceTime
{
    public static async Task<TimeZoneInfo> ZoneAsync(this HomeOpsDbContext db, CancellationToken ct) =>
        TimeZoneInfo.FindSystemTimeZoneById(await db.InstanceSettings.Select(s => s.Timezone).SingleAsync(ct));
}
