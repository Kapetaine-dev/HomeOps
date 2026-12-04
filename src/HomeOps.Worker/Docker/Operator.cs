using HomeOps.Data;
using HomeOps.Data.Docker;
using Microsoft.EntityFrameworkCore;

namespace HomeOps.Worker.Docker;

/// <summary>
/// Procédures locales de l'exploitant (guide d'exploitation), lancées dans l'image du worker, seul client du connecteur.
/// Aucune ne renvoie de commande au connecteur : elles relisent son journal. Levée du verrou d'une intervention UNKNOWN
/// (spec §10.2, REQ-D10) : worker arrêté, journal relu, opérateur et motif enregistrés, historique conservé. Fin du mode de
/// récupération (§19.2, REQ-OPS04) : interventions restaurées rapprochées du journal, puis levée explicite par l'opérateur.
/// </summary>
public static class Operator
{
    public const string Release = "release-intervention";
    public const string EndRecovery = "end-recovery";
    /// <summary>Journal du connecteur durablement illisible (connecteur perdu) : interventions concernées UNKNOWN.</summary>
    public const string Force = "--force";
    public const string Usage = $"usage : {Release} <référence> | {EndRecovery} [{Force}] (guide d'exploitation)";

    /// <summary>
    /// Conservation des opérations terminées par le connecteur : une opération demandée depuis moins longtemps et absente
    /// de son journal n'a jamais été reçue ; au-delà, elle a pu être exécutée puis purgée.
    /// </summary>
    internal static readonly TimeSpan JournalRetention = TimeSpan.FromDays(30);

    public delegate Task<int> Procedure(HomeOpsDbContext db, ConnectorClient connector, TimeProvider clock);

    /// <summary>Lance une procédure sur un schéma correspondant à cette version (REQ-DEP02) ; renvoie le code de sortie.</summary>
    public static async Task<int> RunAsync(IServiceProvider services, Procedure procedure)
    {
        await using var scope = services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<HomeOpsDbContext>();
        if (!await db.SchemaIsCurrentAsync(default))
        {
            Console.WriteLine("Schéma de base incompatible avec cette version : migrer d'abord.");
            return 1;
        }
        return await procedure(db, services.GetRequiredService<ConnectorClient>(), services.GetRequiredService<TimeProvider>());
    }

    /// <summary>
    /// Levée contrôlée du verrou d'une intervention UNKNOWN : refusée tant que le worker tourne ou que le connecteur exécute
    /// encore l'opération. L'intervention reste UNKNOWN ; la levée est enregistrée à part, avec date, motif et opérateur (§10.3).
    /// </summary>
    public static async Task<int> ReleaseAsync(HomeOpsDbContext db, ConnectorClient connector, TimeProvider clock, string id,
        TextReader input, TextWriter output, CancellationToken ct = default)
    {
        if (!Guid.TryParse(id, out var interventionId))
            return Fail(output, "Identifiant d'intervention invalide.");
        var intervention = await db.Interventions.AsNoTracking().SingleOrDefaultAsync(i => i.Id == interventionId, ct);
        if (intervention is null)
            return Fail(output, "Intervention inconnue.");
        if (intervention is not { State: InterventionState.Unknown, LockReleasedAt: null })
            return Fail(output, $"Aucun verrou à lever : intervention {EnumNames<InterventionState>.Write(intervention.State)}"
                + (intervention.LockReleasedAt is null ? "." : ", verrou déjà levé."));
        if (await db.IsAliveAsync(clock.GetUtcNow(), ct))
            return WorkerRunning(output);
        output.WriteLine($"Intervention {intervention.Id} : {EnumNames<InterventionAction>.Write(intervention.Action)} du conteneur "
            + $"{intervention.ContainerId}, demandée le {intervention.RequestedAt:u}, UNKNOWN {intervention.ResultCode}.");
        var journal = Mine(connector, intervention) ? await connector.FindAsync(intervention, ct) : null;
        if (journal?.Status == CommandStatus.Pending)
            return Fail(output, "Journal du connecteur : opération en cours. Réessayer dans quelques minutes : le connecteur la déclare interrompue après 2 min.");
        const string check = " Vérifier sur l'hôte piloté qu'aucune commande Docker n'est en cours sur ce conteneur.";
        output.WriteLine("Journal du connecteur : " + journal?.Status switch
        {
            CommandStatus.Done => $"{EnumNames<InterventionState>.Write(journal.State!.Value)} {journal.Code}".TrimEnd(),
            CommandStatus.Missing => "opération absente (jamais reçue, ou terminée depuis plus de 30 jours).",
            null => "illisible d'ici (autre connecteur que celui du worker, ou aucun configuré)." + check,
            _ => "injoignable." + check,
        });
        var name = Ask(input, output, "Opérateur : ");
        if (name is not { Length: > 0 and <= 100 })
            return Fail(output, "Opérateur requis, 100 caractères au plus.");
        var reason = Ask(input, output, "Motif et vérification faite : ");
        if (reason is not { Length: > 0 and <= 500 })
            return Fail(output, "Motif requis, 500 caractères au plus.");

        await using var tx = await db.Database.BeginTransactionAsync(ct);
        var now = clock.GetUtcNow();
        if (await db.IsAliveAsync(now, ct))
            return WorkerRunning(output);
        var released = await db.Interventions
            .Where(i => i.Id == intervention.Id && i.State == InterventionState.Unknown && i.LockReleasedAt == null)
            .ExecuteUpdateAsync(u => u.SetProperty(i => i.LockReleasedAt, now).SetProperty(i => i.LockReleaseReason, reason)
                .SetProperty(i => i.VerifiedBy, name), ct);
        if (released == 0)
            return Fail(output, "Verrou déjà levé entre-temps.");
        Audit.Add(db, clock, ActorType.Operator, "docker.lock_release", AuditOutcome.Success, at: now, targetId: intervention.Id, actorId: name);
        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);
        output.WriteLine("Verrou levé : le conteneur accepte de nouveau une commande ; l'intervention reste UNKNOWN dans l'historique. "
            + "Relancer le worker.");
        return 0;
    }

    /// <summary>
    /// Fin du mode de récupération : chaque intervention restaurée en file ou en cours prend l'issue du journal du connecteur,
    /// jamais renvoyée. Absente d'un journal antérieur à la demande, elle n'a pas été reçue (close sans envoi) ; journal d'un
    /// autre connecteur ou recréé depuis, elle devient UNKNOWN et bloque son conteneur jusqu'à la levée de son verrou ; encore
    /// en cours, le worker la suit après la levée. Journal du connecteur injoignable : rien n'est modifié, sauf option
    /// <see cref="Force"/>. Le rapprochement est affiché, puis appliqué avec la levée, dans une transaction, une fois
    /// l'opérateur nommé. Les courriels en attente repartent ensuite selon les règles de l'outbox, qui revérifient leur
    /// contexte et les abandonnent à 15 min.
    /// </summary>
    public static async Task<int> EndRecoveryAsync(HomeOpsDbContext db, ConnectorClient connector, TimeProvider clock, TextReader input,
        TextWriter output, bool force = false, CancellationToken ct = default)
    {
        if (await db.RecoverySinceAsync(ct) is not { } since)
        {
            output.WriteLine("L'instance n'est pas en mode de récupération.");
            return 0;
        }
        output.WriteLine($"Mode de récupération depuis le {since:u}.");
        var restored = await db.Interventions.AsNoTracking()
            .Where(i => i.State == InterventionState.Queued || i.State == InterventionState.Running)
            .OrderBy(i => i.RequestedAt).ToListAsync(ct);
        var now = clock.GetUtcNow();
        var unverified = new CommandResult(CommandStatus.Done, InterventionState.Unknown, "RESULT_UNVERIFIED");
        var plan = new List<(Intervention Intervention, CommandResult? Outcome)>();
        var unreadable = 0;
        foreach (var intervention in restored)
        {
            var mine = Mine(connector, intervention);
            var journal = mine ? await connector.FindAsync(intervention, ct) : new CommandResult(CommandStatus.Unreachable);
            if (journal.Status == CommandStatus.Unreachable && (mine || connector.Id is null))
                unreadable++;
            plan.Add((intervention, journal.Status switch
            {
                // État du conteneur peut-être ancien : le relevé suivant le donne (§7.4).
                CommandStatus.Done => journal with { Container = null },
                CommandStatus.Pending => null,
                CommandStatus.Missing when intervention.RequestedAt > now - JournalRetention => CommandResult.Failed(
                    intervention.State == InterventionState.Queued ? Interventions.RestoredNotSent : "OPERATION_NOT_RECEIVED"),
                _ => unverified,
            }));
        }
        if (unreadable > 0 && !force)
            return Fail(output, $"Journal du connecteur injoignable pour {unreadable} intervention(s) : rien n'est modifié, le mode reste "
                + $"posé. Rétablir le connecteur puis relancer ; s'il est perdu : {EndRecovery} {Force} (interventions concernées UNKNOWN).");
        foreach (var (intervention, outcome) in plan)
            output.WriteLine($"  {intervention.Id} {EnumNames<InterventionAction>.Write(intervention.Action)} "
                + $"{EnumNames<InterventionState>.Write(intervention.State)} : " + (outcome is null
                    ? "en cours dans le connecteur, suivie par le worker après la levée."
                    : $"{EnumNames<InterventionState>.Write(outcome.State!.Value)} {outcome.Code}".TrimEnd()));
        var name = Ask(input, output, "Opérateur : ");
        if (name is not { Length: > 0 and <= 100 })
            return Fail(output, "Opérateur requis, 100 caractères au plus : rien n'est modifié.");

        await using var tx = await db.Database.BeginTransactionAsync(ct);
        now = clock.GetUtcNow();
        var reconciled = 0;
        foreach (var (intervention, outcome) in plan)
        {
            if (outcome is null)
                reconciled += await db.Interventions.Where(i => i.Id == intervention.Id && i.State == intervention.State).ExecuteUpdateAsync(u => u
                    .SetProperty(i => i.State, InterventionState.Running).SetProperty(i => i.DispatchedAt, now), ct);
            else if (await InterventionDispatcher.SettleAsync(db, intervention, intervention.State, outcome, now, ct))
                reconciled++;
        }
        if (await db.InstanceSettings.Where(s => s.RecoverySince != null)
                .ExecuteUpdateAsync(u => u.SetProperty(s => s.RecoverySince, (DateTimeOffset?)null), ct) == 0)
            return Fail(output, "Mode de récupération déjà levé entre-temps : rien n'est modifié.");
        Audit.Add(db, clock, ActorType.Operator, "recovery.end", AuditOutcome.Success, at: now, actorId: name);
        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);
        var pending = await db.Notifications.CountAsync(n => n.State == NotificationState.Pending, ct);
        output.WriteLine($"Mode de récupération levé : commandes et courriels réactivés ; {reconciled} intervention(s) rapprochée(s), "
            + $"{pending} courriel(s) en attente.");
        return 0;
    }

    /// <summary>Intervention envoyée au connecteur du worker : seul son journal est lisible d'ici.</summary>
    private static bool Mine(ConnectorClient connector, Intervention intervention) =>
        connector.Id is not null && intervention.ConnectorId == connector.Id;

    private static string? Ask(TextReader input, TextWriter output, string prompt)
    {
        output.Write(prompt);
        return input.ReadLine()?.Trim();
    }

    private static int WorkerRunning(TextWriter output) => Fail(output,
        "Le worker tourne : l'arrêter d'abord (docker compose stop worker). Arrêté sans arrêt propre, il est réputé arrêté 90 s après son dernier signal.");

    private static int Fail(TextWriter output, string message)
    {
        output.WriteLine(message);
        return 1;
    }
}
