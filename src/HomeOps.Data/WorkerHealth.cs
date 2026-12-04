using Microsoft.EntityFrameworkCore;

namespace HomeOps.Data;

/// <summary>
/// Heartbeat interne du worker (spec §19.1) : écrit toutes les 30 s, readiness en défaut au-delà de 90 s ou dès un arrêt
/// propre.
/// </summary>
public static class WorkerHealth
{
    public const string WorkerId = "worker";
    public static readonly TimeSpan Period = TimeSpan.FromSeconds(30);
    public static readonly TimeSpan MaxAge = TimeSpan.FromSeconds(90);

    /// <summary>Signale le worker vivant, sauf si le schéma ne correspond pas à cette version (REQ-DEP02) : renvoie false.</summary>
    public static async Task<bool> TryBeatAsync(this HomeOpsDbContext db, DateTimeOffset now, TimeSpan lag, CancellationToken ct)
    {
        if (!await db.SchemaIsCurrentAsync(ct))
            return false;
        var beat = await db.WorkerHeartbeats.FindAsync([WorkerId], ct);
        if (beat is null)
            db.WorkerHeartbeats.Add(beat = new WorkerHeartbeat { WorkerId = WorkerId, SchemaVersion = db.SchemaVersion });
        beat.LastSeenAt = now;
        beat.LoopLagMs = (int)Math.Max(0, lag.TotalMilliseconds);
        beat.SchemaVersion = db.SchemaVersion;
        beat.Status = WorkerStatus.Running;
        await db.SaveChangesAsync(ct);
        return true;
    }

    /// <summary>Arrêt propre, une fois les autres traitements arrêtés : le worker est réputé arrêté sans attendre 90 s.</summary>
    public static Task MarkStoppingAsync(this HomeOpsDbContext db, CancellationToken ct) =>
        db.WorkerHeartbeats.Where(b => b.WorkerId == WorkerId).ExecuteUpdateAsync(u => u.SetProperty(b => b.Status, WorkerStatus.Stopping), ct);

    public static Task<bool> IsAliveAsync(this HomeOpsDbContext db, DateTimeOffset now, CancellationToken ct)
    {
        var since = now - MaxAge;
        return db.WorkerHeartbeats.AnyAsync(b => b.Status == WorkerStatus.Running && b.LastSeenAt >= since, ct);
    }
}
