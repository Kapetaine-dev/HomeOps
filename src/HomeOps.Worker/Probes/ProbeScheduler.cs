using System.Collections.Concurrent;
using HomeOps.Data;
using HomeOps.Data.Monitoring;
using Microsoft.EntityFrameworkCore;

namespace HomeOps.Worker.Probes;

/// <summary>
/// Ordonnancement des sondes (spec §7.2, REQ-P06 à P09) : 5 contrôles réseau au plus en parallèle, une exécution à la fois
/// par sonde, contrôles immédiats en premier dans la même file. Chaque contrôle est replanifié à sa fin plus l'intervalle ;
/// au démarrage et après une panne, les échéances manquées sont étalées sur 10 s au lieu d'être rejouées en rafale.
/// Un seul worker par instance : l'exclusion par sonde est tenue en mémoire.
/// </summary>
public sealed class ProbeScheduler(IServiceScopeFactory scopes, ProbeRunner runner, TimeProvider clock, ILogger<ProbeScheduler> logger)
    : BackgroundService
{
    public const int MaxParallel = 5;
    private static readonly TimeSpan Tick = TimeSpan.FromSeconds(1);
    private readonly ConcurrentDictionary<Guid, Task> running = new();

    private sealed record Job(Guid ProbeId, Guid? RequestId);

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(Tick, clock);
        // Une panne qui dure n'est journalisée qu'une fois, à son début, puis à son rétablissement.
        var (replan, failing) = (true, false);
        try
        {
            do
            {
                try
                {
                    if (replan && !await ReplanAsync(stoppingToken))
                    {
                        if (!failing)
                            logger.LogError("Schéma de base incompatible avec cette version : aucune sonde exécutée (REQ-DEP02).");
                        failing = true;
                        continue;
                    }
                    replan = false;
                    await DispatchAsync(stoppingToken);
                    if (failing)
                        logger.LogInformation("Ordonnancement des sondes rétabli.");
                    failing = false;
                }
                catch (Exception e) when (!stoppingToken.IsCancellationRequested)
                {
                    if (!failing)
                        logger.LogError(e, "Ordonnancement des sondes interrompu : reprise avec étalement dès que possible.");
                    (replan, failing) = (true, true);
                }
            } while (await timer.WaitForNextTickAsync(stoppingToken));
        }
        finally
        {
            await IdleAsync();
        }
    }

    /// <summary>Attend la fin des contrôles en cours.</summary>
    internal Task IdleAsync() => Task.WhenAll(running.Values);

    /// <summary>
    /// Étale sur 10 s les échéances manquées ou absentes : une seule exécution reprend par sonde (REQ-P08). Renvoie false si
    /// le schéma ne correspond pas à cette version : aucun contrôle n'est alors lancé (REQ-DEP02).
    /// </summary>
    internal async Task<bool> ReplanAsync(CancellationToken ct)
    {
        await using var scope = scopes.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<HomeOpsDbContext>();
        if (!await db.SchemaIsCurrentAsync(ct))
            return false;
        await SpreadAsync(db, overdue: true, ct);
        return true;
    }

    /// <summary>Lance les contrôles dus et les contrôles immédiats en attente, dans la limite des places libres.</summary>
    internal async Task DispatchAsync(CancellationToken ct)
    {
        await using var scope = scopes.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<HomeOpsDbContext>();
        // Maintenance échue terminée avant toute détection, y compris à la reprise (REQ-I08).
        await db.EndExpiredMaintenancesAsync(clock.GetUtcNow(), ct);
        await SpreadAsync(db, overdue: false, ct);
        var busy = running.Keys.ToArray();
        // Demande restée RUNNING sans exécution vivante (arrêt du worker, base perdue) : terminée en échec, sans rejeu.
        await db.CheckRequests.Where(r => r.State == CheckRequestState.Running && !busy.Contains(r.ProbeId))
            .ExecuteUpdateAsync(u => u.SetProperty(r => r.State, CheckRequestState.Failed), ct);
        var free = MaxParallel - busy.Length;
        if (free <= 0)
            return;
        var requests = await db.CheckRequests.Where(r => r.State == CheckRequestState.Pending && !busy.Contains(r.ProbeId))
            .OrderBy(r => r.RequestedAt).Take(free).Select(r => new Job(r.ProbeId, r.Id)).ToListAsync(ct);
        var requested = requests.Select(j => j.ProbeId).ToArray();
        var now = clock.GetUtcNow();
        // SUSPENDED : périodicité arrêtée, seul un contrôle immédiat passe (REQ-I07).
        var due = await db.Probes.Where(p => p.RetiredAt == null && p.NextDueAt <= now && !busy.Contains(p.Id) && !requested.Contains(p.Id)
                && db.Services.Any(s => s.Id == p.ServiceId && s.Mode != ServiceMode.Suspended))
            .OrderBy(p => p.NextDueAt).Take(free - requests.Count).Select(p => new Job(p.Id, null)).ToListAsync(ct);
        foreach (var job in requests.Concat(due))
            Start(job, ct);
    }

    /// <summary>Première échéance tirée dans les 10 s (spec §7.2) ; overdue l'applique aussi aux échéances dépassées.</summary>
    private Task<int> SpreadAsync(HomeOpsDbContext db, bool overdue, CancellationToken ct)
    {
        var now = clock.GetUtcNow();
        return db.Database.ExecuteSqlInterpolatedAsync($"""
            UPDATE probe SET next_due_at = {now} + random() * interval '10 seconds'
            WHERE retired_at IS NULL AND (next_due_at IS NULL OR ({overdue} AND next_due_at < {now}))
            """, ct);
    }

    private void Start(Job job, CancellationToken stopping)
    {
        // Tâche créée à froid : enregistrée avant de démarrer, elle ne peut se retirer avant d'avoir été ajoutée.
        var cold = new Task<Task>(() => RunAsync(job, stopping));
        running[job.ProbeId] = cold.Unwrap();
        cold.Start(TaskScheduler.Default);
    }

    private async Task RunAsync(Job job, CancellationToken stopping)
    {
        try
        {
            await CheckAsync(job, stopping);
        }
        catch (Exception e) when (!stopping.IsCancellationRequested)
        {
            logger.LogError(e, "Contrôle de la sonde {ProbeId} non enregistré.", job.ProbeId);
            await PostponeAsync(job.ProbeId);
        }
        catch (OperationCanceledException)
        {
            // Arrêt du worker : rien n'est enregistré, la demande éventuelle échouera à la reprise.
        }
        finally
        {
            running.TryRemove(job.ProbeId, out _);
        }
    }

    /// <summary>Enregistrement impossible : l'échéance est quand même repoussée, sans relance de la sonde à chaque seconde.</summary>
    private async Task PostponeAsync(Guid probeId)
    {
        try
        {
            await using var scope = scopes.CreateAsyncScope();
            var now = clock.GetUtcNow();
            await scope.ServiceProvider.GetRequiredService<HomeOpsDbContext>().Database.ExecuteSqlInterpolatedAsync(
                $"UPDATE probe SET next_due_at = {now} + interval_seconds * interval '1 second' WHERE id = {probeId} AND next_due_at <= {now}");
        }
        catch (Exception e)
        {
            logger.LogDebug(e, "Échéance de la sonde {ProbeId} non repoussée : la reprise l'étalera.", probeId);
        }
    }

    private async Task CheckAsync(Job job, CancellationToken stopping)
    {
        await using var scope = scopes.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<HomeOpsDbContext>();
        var target = await (from p in db.Probes.AsNoTracking()
                            join s in db.Services on p.ServiceId equals s.Id
                            where p.Id == job.ProbeId && p.RetiredAt == null
                            select new { Probe = p, s.ModeRevision }).SingleOrDefaultAsync(stopping);
        if (job.RequestId is { } requestId)
        {
            var next = target is null ? CheckRequestState.Failed : CheckRequestState.Running;
            if (await db.CheckRequests.Where(r => r.Id == requestId && r.State == CheckRequestState.Pending)
                    .ExecuteUpdateAsync(u => u.SetProperty(r => r.State, next), stopping) == 0)
                return;
        }
        if (target is null)
            return;

        var probe = target.Probe;
        var startedAt = clock.GetUtcNow();
        var started = clock.GetTimestamp();
        Observation observation;
        try
        {
            observation = await runner.RunAsync(probe, stopping);
        }
        catch (Exception e) when (!stopping.IsCancellationRequested)
        {
            // Panne de HomeOps, pas de la cible : conservée pour diagnostic, sans compter comme échec (REQ-P09).
            logger.LogError(e, "Erreur interne pendant le contrôle de la sonde {ProbeId}.", probe.Id);
            observation = new Observation(ProbeOutcome.ErrorInternal, ProbeErrors.Internal);
        }
        var elapsed = clock.GetElapsedTime(started);
        var observedAt = clock.GetUtcNow();
        if (observedAt < startedAt)
            observedAt = startedAt; // horloge système reculée pendant la tentative : la durée reste monotone

        var result = new ProbeResult
        {
            Id = Guid.CreateVersion7(), ExecutionId = Guid.CreateVersion7(), ProbeId = probe.Id, ProbeRevision = probe.Revision,
            ModeRevision = target.ModeRevision, StartedAt = startedAt, ObservedAt = observedAt, DurationMs = (int)elapsed.TotalMilliseconds,
            Outcome = observation.Outcome, ErrorCode = observation.ErrorCode, HttpStatus = observation.HttpStatus,
            TlsNotAfter = observation.TlsNotAfter, Fingerprint = observation.Fingerprint,
        };
        // Enregistrement et intégration en une transaction : un résultat n'est appliqué qu'une fois (REQ-P10).
        await using var tx = await db.Database.BeginTransactionAsync(stopping);
        var locked = await db.LockAsync(probe.Id, stopping);
        if (locked is null)
            return; // sonde supprimée pendant le contrôle : résultat obsolète, rien n'est recréé
        var (current, service) = locked.Value;
        db.ProbeResults.Add(result);
        await db.ApplyAsync(current, service, result, stopping);
        await db.SaveChangesAsync(stopping);
        // Prochaine échéance : fin du contrôle plus l'intervalle, sauf révision ou mode changés entre-temps (déjà replanifiés).
        if (current.Revision == probe.Revision && result.ModeRevision == service.ModeRevision)
        {
            var nextDue = observedAt.AddSeconds(probe.IntervalSeconds);
            await db.Probes.Where(p => p.Id == probe.Id).ExecuteUpdateAsync(u => u.SetProperty(p => p.NextDueAt, nextDue), stopping);
        }
        if (job.RequestId is { } done)
            await db.CheckRequests.Where(r => r.Id == done)
                .ExecuteUpdateAsync(u => u.SetProperty(r => r.State, CheckRequestState.Done).SetProperty(r => r.ResultId, result.Id), stopping);
        await tx.CommitAsync(stopping);
    }
}
