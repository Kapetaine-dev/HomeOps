using HomeOps.Data;
using Microsoft.Extensions.Diagnostics.HealthChecks;

namespace HomeOps.Web;

/// <summary>
/// Readiness (spec §14.1, §19.1) : base joignable, schéma compatible et worker vivant. La réponse ne dit que
/// Healthy ou Unhealthy ; la cause va au journal, réservé à l'exploitant.
/// </summary>
public sealed class ReadinessCheck(HomeOpsDbContext db, TimeProvider clock) : IHealthCheck
{
    public async Task<HealthCheckResult> CheckHealthAsync(HealthCheckContext context, CancellationToken ct = default)
    {
        if (!await db.SchemaIsCurrentAsync(ct))
            return HealthCheckResult.Unhealthy("Schéma de base incompatible avec cette version.");
        return await db.IsAliveAsync(clock.GetUtcNow(), ct)
            ? HealthCheckResult.Healthy()
            : HealthCheckResult.Unhealthy("Aucun heartbeat récent du worker.");
    }
}
