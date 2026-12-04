using System.Security.Cryptography;
using System.Text;
using HomeOps.Data.Monitoring;
using Microsoft.EntityFrameworkCore;

namespace HomeOps.Data.Docker;

public enum InterventionOutcome { Queued, Replayed, KeyConflict, Stale, Busy, Missing }

/// <summary>Commande confirmée par l'administrateur (REQ-D03) : protection et maintenance pour un arrêt seulement (REQ-D05).</summary>
public sealed record InterventionRequest(InterventionAction Action, int Revision, Guid Key, ProtectionMode? Protection = null,
    TimeSpan? Maintenance = null);

/// <summary>
/// Interventions Docker (spec §10.2, PIL-01 à PIL-03) : le Web met une commande en file, le worker l'envoie au connecteur.
/// Une seule intervention bloque un couple connecteur/conteneur (REQ-D04, index unique) ; une même clé d'idempotence et une
/// même empreinte désignent une seule intervention (REQ-D08).
/// </summary>
public static class Interventions
{
    /// <summary>Délai d'une commande côté worker (spec §10.2) : au-delà, l'issue est relue dans le journal du connecteur.</summary>
    public static readonly TimeSpan CommandTimeout = TimeSpan.FromSeconds(30);

    /// <summary>
    /// Attente maximale en file : au-delà (worker arrêté), la commande est close sans envoi, jamais exécutée à retardement.
    /// Plus longue que l'âge maximal du heartbeat (90 s) : une commande acceptée par un worker réputé vivant a le temps de partir.
    /// </summary>
    public static readonly TimeSpan QueueTimeout = TimeSpan.FromMinutes(2);

    /// <summary>En file dans la sauvegarde restaurée et absente du journal du connecteur : close sans envoi (spec §19.2).</summary>
    public const string RestoredNotSent = "RESTORED_NOT_SENT";

    /// <summary>Absente d'un journal du connecteur recréé depuis la demande (volume perdu) : issue invérifiable.</summary>
    public const string JournalReset = "JOURNAL_RESET";

    public static bool IsTerminal(this InterventionState state) => state is InterventionState.Succeeded or InterventionState.Failed;

    /// <summary>Interventions qui bloquent leur conteneur : en file, en cours, ou indéterminées sans levée du verrou (REQ-D04, REQ-D10).</summary>
    public static IQueryable<Intervention> Blocking(this IQueryable<Intervention> interventions) =>
        interventions.Where(i => i.State == InterventionState.Queued || i.State == InterventionState.Running
            || (i.State == InterventionState.Unknown && i.LockReleasedAt == null));

    /// <summary>
    /// Empreinte de la demande (spec §14.3) : la liaison, unique, désigne l'instance et la cible ; avec connecteur, conteneur,
    /// révision, action et protection. La durée de maintenance n'en fait pas partie.
    /// </summary>
    public static byte[] Hash(Guid associationId, string connectorId, string containerId, int revision, InterventionAction action,
        ProtectionMode? protection) =>
        SHA256.HashData(Encoding.UTF8.GetBytes(string.Join('\n', associationId, connectorId, containerId, revision,
            EnumNames<InterventionAction>.Write(action), protection is { } p ? EnumNames<ProtectionMode>.Write(p) : "")));

    /// <summary>
    /// Dans la transaction de l'appelant : verrouille le service puis ses liaisons (ordre de l'association et de la
    /// suppression), reconnaît une clé déjà utilisée, contrôle la révision et l'absence d'intervention bloquante, protège le
    /// service avant un arrêt, puis ajoute l'intervention QUEUED. La protection et la mise en file sont validées ensemble :
    /// un échec de persistance n'envoie rien (REQ-D05). Une maintenance en cours qui couvre la durée choisie est conservée ;
    /// plus courte, ou échue sans être close, elle est remplacée : jamais abrégée. Un démarrage ou un redémarrage ne lève
    /// aucune protection (REQ-D06).
    /// L'appelant enregistre (SaveChanges), ce qui fait jouer les index uniques.
    /// </summary>
    public static async Task<(InterventionOutcome Outcome, Intervention? Intervention)> EnqueueAsync(this HomeOpsDbContext db,
        Guid serviceId, InterventionRequest request, DateTimeOffset now, CancellationToken ct)
    {
        var service = await db.LockServiceAsync(serviceId, ct);
        if (service is null)
            return (InterventionOutcome.Missing, null);
        await db.Database.ExecuteSqlInterpolatedAsync($"SELECT 1 FROM docker_association WHERE service_id = {serviceId} FOR UPDATE", ct);
        if (await db.KnownAsync(serviceId, request, ct) is { } known)
            return known;
        var association = await db.DockerAssociations.AsNoTracking()
            .SingleOrDefaultAsync(a => a.ServiceId == serviceId && a.InactiveAt == null, ct);
        if (association is null || association.Revision != request.Revision)
            return (InterventionOutcome.Stale, null);
        if (await db.Interventions.Blocking().AnyAsync(i => i.ConnectorId == association.ConnectorId && i.ContainerId == association.ContainerId, ct))
            return (InterventionOutcome.Busy, null);
        if (request.Protection is { } protection)
        {
            var mode = protection == ProtectionMode.Maintenance ? ServiceMode.Maintenance : ServiceMode.Suspended;
            var endsAt = now + request.Maintenance; // sans échéance pour une suspension
            var covered = service.Mode == mode && (mode == ServiceMode.Suspended
                || await db.Maintenances.AnyAsync(m => m.ServiceId == serviceId && m.EndedAt == null && m.EndsAt >= endsAt, ct));
            if (!covered)
                await db.ChangeAsync(service, mode, now, ct, endsAt, "Arrêt du conteneur");
        }
        var intervention = new Intervention
        {
            Id = Guid.CreateVersion7(), AssociationId = association.Id, ConnectorId = association.ConnectorId,
            ContainerId = association.ContainerId, IdempotencyKey = request.Key, Action = request.Action,
            RequestHash = Hash(association.Id, association.ConnectorId, association.ContainerId, request.Revision, request.Action, request.Protection),
            ProtectionSnapshot = request.Protection, State = InterventionState.Queued, RequestedAt = now,
        };
        db.Interventions.Add(intervention);
        return (InterventionOutcome.Queued, intervention);
    }

    /// <summary>
    /// Clé déjà utilisée : même service et même empreinte sur sa propre cible, la même intervention ; sinon un conflit, sans
    /// exécution (REQ-D08).
    /// </summary>
    public static async Task<(InterventionOutcome Outcome, Intervention Intervention)?> KnownAsync(this HomeOpsDbContext db,
        Guid serviceId, InterventionRequest request, CancellationToken ct)
    {
        if (await db.Interventions.AsNoTracking().SingleOrDefaultAsync(i => i.IdempotencyKey == request.Key, ct) is not { } known)
            return null;
        var same = await db.DockerAssociations.AnyAsync(a => a.Id == known.AssociationId && a.ServiceId == serviceId, ct)
            && known.RequestHash.AsSpan().SequenceEqual(
                Hash(known.AssociationId, known.ConnectorId, known.ContainerId, request.Revision, request.Action, request.Protection));
        return (same ? InterventionOutcome.Replayed : InterventionOutcome.KeyConflict, known);
    }
}
