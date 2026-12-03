using System.Text.RegularExpressions;
using HomeOps.Data.Monitoring;
using Microsoft.EntityFrameworkCore;

namespace HomeOps.Data.Docker;

public enum AssociationOutcome { Associated, Unchanged, Stale, Busy, Taken, Missing }

/// <summary>
/// Association d'un conteneur à un service (SRV-03, spec §10.5) : une liaison active par service et par conteneur, la
/// précédente reste inactive dans l'historique ; refusée tant qu'une intervention bloque l'ancien ou le nouveau conteneur.
/// Le conteneur est d'abord vérifié par le worker, seul client du connecteur (ARB-R17). Cette vérification valide la
/// saisie : la sécurité reste au connecteur, qui revérifie à chaque lecture et à chaque commande.
/// </summary>
public static partial class Associations
{
    /// <summary>Attente maximale de la vérification par le Web ; le worker clôt sans appel une demande plus ancienne.</summary>
    public static readonly TimeSpan Wait = TimeSpan.FromSeconds(8);
    private static readonly TimeSpan Poll = TimeSpan.FromMilliseconds(250);
    public const string Expired = "EXPIRED", NotConfigured = "CONNECTOR_NOT_CONFIGURED";

    /// <summary>Relevé de l'état des conteneurs associés par le worker (DEC04) et délai de réponse du connecteur.</summary>
    public const int ReadingSeconds = 30, TimeoutSeconds = 5;

    [GeneratedRegex(@"^[0-9a-f]{64}\z")]
    public static partial Regex FullId();

    /// <summary>
    /// État relevé encore actuel : au-delà de deux relevés et d'un délai sans nouvelle valeur (worker arrêté ou en échec),
    /// il n'est plus présenté comme actuel (spec §7.4).
    /// </summary>
    public static bool IsCurrent(this DockerAssociation association, DateTimeOffset now) =>
        association.LastObservedAt is { } at && !ServiceStatuses.IsStale(at, ReadingSeconds, TimeoutSeconds, now);

    /// <summary>Interventions qui bloquent leur conteneur : en file, en cours, ou indéterminées sans levée du verrou (REQ-D04, REQ-D10).</summary>
    public static IQueryable<Intervention> Blocking(this IQueryable<Intervention> interventions) =>
        interventions.Where(i => i.State == InterventionState.Queued || i.State == InterventionState.Running
            || (i.State == InterventionState.Unknown && i.LockReleasedAt == null));

    /// <summary>
    /// Refus éventuel, avec le service qui détient déjà le conteneur. Sans vérification (avant d'interroger le connecteur),
    /// seuls le service et la révision sont contrôlés : le reste porte sur le couple connecteur/conteneur vérifié. Un
    /// conteneur déjà associé à ce service l'emporte sur la révision : un double envoi n'est pas un conflit.
    /// </summary>
    public static async Task<(AssociationOutcome? Refusal, string? Holder)> RefusalAsync(this HomeOpsDbContext db, Guid serviceId,
        int revision, ContainerCheck? check, CancellationToken ct)
    {
        if (!await db.Services.AnyAsync(s => s.Id == serviceId, ct))
            return (AssociationOutcome.Missing, null);
        var current = await db.DockerAssociations.Where(a => a.ServiceId == serviceId && a.InactiveAt == null)
            .Select(a => new { a.Revision, a.ConnectorId, a.ContainerId }).SingleOrDefaultAsync(ct);
        if (check is not null && current is not null && current.ConnectorId == check.ConnectorId && current.ContainerId == check.ContainerId)
            return (AssociationOutcome.Unchanged, null);
        if ((current?.Revision ?? 0) != revision)
            return (AssociationOutcome.Stale, null);
        if (check is null)
            return (null, null);
        var (connectorId, containerId) = (check.ConnectorId!, check.ContainerId);
        var holder = await db.DockerAssociations
            .Where(a => a.InactiveAt == null && a.ConnectorId == connectorId && a.ContainerId == containerId)
            .Join(db.Services, a => a.ServiceId, s => s.Id, (_, s) => s.Name).SingleOrDefaultAsync(ct);
        if (holder is not null)
            return (AssociationOutcome.Taken, holder);
        var (oldConnector, oldContainer) = (current?.ConnectorId, current?.ContainerId);
        var busy = await db.Interventions.Blocking().AnyAsync(i => (i.ConnectorId == connectorId && i.ContainerId == containerId)
            || (oldConnector != null && i.ConnectorId == oldConnector && i.ContainerId == oldContainer), ct);
        return (busy ? AssociationOutcome.Busy : null, null);
    }

    /// <summary>
    /// Demande au worker de vérifier le conteneur et attend sa réponse, hors de toute transaction ; sans réponse dans le
    /// délai, la demande est close (FAILED, EXPIRED). Délai mesuré sur l'horloge monotone.
    /// </summary>
    public static async Task<ContainerCheck> CheckAsync(this HomeOpsDbContext db, string containerId, TimeProvider clock, CancellationToken ct)
    {
        var id = Guid.CreateVersion7();
        db.ContainerChecks.Add(new ContainerCheck { Id = id, ContainerId = containerId, RequestedAt = clock.GetUtcNow() });
        await db.SaveChangesAsync(ct);
        var started = clock.GetTimestamp();
        while (clock.GetElapsedTime(started) < Wait)
        {
            await Task.Delay(Poll, clock, ct);
            var check = await db.ContainerChecks.AsNoTracking().SingleAsync(c => c.Id == id, ct);
            if (check.State != ContainerCheckState.Pending)
                return check;
        }
        await db.ContainerChecks.Where(c => c.Id == id && c.State == ContainerCheckState.Pending).ExecuteUpdateAsync(u => u
            .SetProperty(c => c.State, ContainerCheckState.Failed).SetProperty(c => c.ResultCode, Expired), ct);
        return await db.ContainerChecks.AsNoTracking().SingleAsync(c => c.Id == id, ct);
    }

    /// <summary>
    /// Dans la transaction de l'appelant : verrouille la ligne du service, qui existe toujours et sérialise aussi deux premières
    /// associations, puis ses liaisons, comme la suppression du service (une intervention ne verrouille que sa liaison) ;
    /// refait les contrôles, désactive l'ancienne liaison et ajoute la nouvelle, avec l'état observé par la vérification.
    /// L'appelant enregistre (SaveChanges), ce qui fait jouer les index uniques.
    /// </summary>
    public static async Task<(AssociationOutcome Outcome, string? Holder)> AssociateAsync(this HomeOpsDbContext db, Guid serviceId,
        int revision, ContainerCheck check, DateTimeOffset now, CancellationToken ct)
    {
        await db.Database.ExecuteSqlInterpolatedAsync($"SELECT 1 FROM service WHERE id = {serviceId} FOR UPDATE", ct);
        await db.Database.ExecuteSqlInterpolatedAsync($"SELECT 1 FROM docker_association WHERE service_id = {serviceId} FOR UPDATE", ct);
        var (refusal, holder) = await db.RefusalAsync(serviceId, revision, check, ct);
        if (refusal is { } outcome)
            return (outcome, holder);
        var last = await db.DockerAssociations.Where(a => a.ServiceId == serviceId).MaxAsync(a => (int?)a.Revision, ct) ?? 0;
        await db.DockerAssociations.Where(a => a.ServiceId == serviceId && a.InactiveAt == null)
            .ExecuteUpdateAsync(u => u.SetProperty(a => a.InactiveAt, now), ct);
        db.DockerAssociations.Add(new DockerAssociation
        {
            Id = Guid.CreateVersion7(), ServiceId = serviceId, ConnectorId = check.ConnectorId!, ContainerId = check.ContainerId,
            Revision = last + 1, ActiveFrom = now, LastState = check.ObservedState, LastObservedAt = check.ObservedAt,
        });
        return (AssociationOutcome.Associated, null);
    }
}
