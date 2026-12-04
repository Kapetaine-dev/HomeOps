using HomeOps.Data;
using HomeOps.Data.Docker;
using HomeOps.Data.Monitoring;
using HomeOps.Web.Auth;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Npgsql;

namespace HomeOps.Web.Controllers;

/// <summary>Conteneur associé à un service : association (SRV-03) et interventions (PIL-01 à PIL-03, spec §10).</summary>
public sealed partial class ServicesController
{
    /// <summary>
    /// Associe un conteneur par son identifiant complet (SRV-03, REQ-D01) : vérifié par le worker auprès du connecteur, puis
    /// enregistré comme liaison active ; l'ancienne reste dans l'historique (spec §10.5). La révision affichée refuse un
    /// changement concurrent ; un refus du connecteur est audité.
    /// </summary>
    [HttpPost("{id:guid}/docker")]
    public async Task<IActionResult> Associate(Guid id, string? containerId, int associationRevision, CancellationToken ct)
    {
        var input = containerId?.Trim().ToLowerInvariant() ?? "";
        switch ((await db.RefusalAsync(id, associationRevision, null, ct)).Refusal)
        {
            case AssociationOutcome.Missing:
                return NotFound();
            case AssociationOutcome.Stale:
                return await DockerFailureAsync(id, input, StatusCodes.Status409Conflict, null, StaleAssociation, ct);
        }
        if (!Associations.FullId().IsMatch(input))
            return await DockerFailureAsync(id, input, StatusCodes.Status400BadRequest, nameof(containerId),
                "Saisissez l'identifiant complet du conteneur : 64 caractères hexadécimaux.", ct);
        if (!await db.IsAliveAsync(clock.GetUtcNow(), ct))
            return await DockerFailureAsync(id, input, StatusCodes.Status503ServiceUnavailable, null,
                "Vérification impossible : le worker ne répond pas. Réessayez dans un instant.", ct);
        var check = await db.CheckAsync(input, clock, ct);
        if (check.State != ContainerCheckState.Done)
            return await DockerFailureAsync(id, input, StatusCodes.Status503ServiceUnavailable, null, check.ResultCode switch
            {
                Associations.NotConfigured => "Vérification impossible : aucun connecteur Docker n'est configuré pour le worker.",
                Associations.Expired => "Vérification impossible : le worker n'a pas traité la demande à temps. Réessayez dans un instant.",
                _ => "Vérification impossible : le connecteur Docker n'a pas répondu. Réessayez dans un instant.",
            }, ct);
        if (check.ResultCode is { } refused)
        {
            Audit.Add(db, clock, ActorType.Admin, "docker.associate", AuditOutcome.Denied, HttpContext.TraceIdentifier, targetId: id);
            await db.SaveChangesAsync(ct);
            return await DockerFailureAsync(id, input, StatusCodes.Status422UnprocessableEntity, nameof(containerId), Ui.DockerRefusal(refused), ct);
        }
        var (outcome, holder) = await AssociateAsync(id, associationRevision, check, ct);
        return outcome switch
        {
            AssociationOutcome.Associated => Redirect($"/services/{id}?docker=associated"),
            AssociationOutcome.Unchanged => Redirect($"/services/{id}?docker=unchanged"),
            AssociationOutcome.Missing => NotFound(),
            AssociationOutcome.Taken => await DockerFailureAsync(id, input, StatusCodes.Status409Conflict, nameof(containerId),
                holder is null ? "Ce conteneur est déjà associé à un autre service." : $"Ce conteneur est déjà associé au service « {holder} ».", ct),
            AssociationOutcome.Busy => await DockerFailureAsync(id, input, StatusCodes.Status409Conflict, null,
                "Association impossible : une opération Docker est en cours ou indéterminée sur ce conteneur ou l'ancien.", ct),
            _ => await DockerFailureAsync(id, input, StatusCodes.Status409Conflict, null, StaleAssociation, ct),
        };
    }

    private const string StaleAssociation = "Le conteneur associé a changé entre-temps : vérifiez-le avant de recommencer.";

    /// <summary>
    /// Transaction de l'association. Une course perdue sur un index unique ou une clé étrangère est requalifiée après coup
    /// par les mêmes contrôles (inchangé, déjà pris, périmé, service supprimé), jamais d'après le nom de la contrainte.
    /// </summary>
    private async Task<(AssociationOutcome Outcome, string? Holder)> AssociateAsync(Guid id, int revision, ContainerCheck check, CancellationToken ct)
    {
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        var result = await db.AssociateAsync(id, revision, check, clock.GetUtcNow(), ct);
        if (result.Outcome != AssociationOutcome.Associated)
            return result;
        Audit.Add(db, clock, ActorType.Admin, "docker.associate", AuditOutcome.Success, HttpContext.TraceIdentifier, targetId: id);
        try
        {
            await db.SaveChangesAsync(ct);
        }
        catch (DbUpdateException e) when (e.InnerException is PostgresException
            { SqlState: PostgresErrorCodes.UniqueViolation or PostgresErrorCodes.ForeignKeyViolation })
        {
            db.ChangeTracker.Clear();
            await tx.RollbackAsync(ct);
            var (refusal, holder) = await db.RefusalAsync(id, revision, check, ct);
            return (refusal ?? AssociationOutcome.Stale, holder);
        }
        await tx.CommitAsync(ct);
        return result;
    }

    private async Task<IActionResult> DockerFailureAsync(Guid id, string input, int status, string? field, string message, CancellationToken ct)
    {
        var service = await db.Services.AsNoTracking().FirstOrDefaultAsync(s => s.Id == id, ct);
        if (service is null)
            return NotFound();
        ModelState.AddModelError(field ?? string.Empty, message);
        Response.StatusCode = status;
        return View("Index", await PageAsync(null, service, "overview", ct) with { ContainerInput = input });
    }

    /// <summary>
    /// Commande confirmée sur le conteneur associé (PIL-01 à PIL-03) : action et cible confirmées, révision de la liaison
    /// (REQ-D03), protection choisie avant un arrêt et persistée avec la mise en file (REQ-D05). Le worker l'envoie ensuite :
    /// la réponse accuse la prise en charge, jamais un succès Docker (spec §10.3).
    /// </summary>
    [HttpPost("{id:guid}/interventions")]
    public async Task<IActionResult> Intervene(Guid id, string? action, int associationRevision, Guid key, bool confirmed,
        string? protection, int? durationMinutes, CancellationToken ct)
    {
        if (!Enum.TryParse<InterventionAction>(action, out var verb) || !Enum.IsDefined(verb) || key == Guid.Empty)
            return BadRequest();
        if (!confirmed)
            return await InterventionFailureAsync(id, StatusCodes.Status400BadRequest, "Confirmez l'action et sa cible.", verb, ct);
        ProtectionMode? guard = null;
        TimeSpan? maintenance = null;
        if (verb == InterventionAction.Stop)
        {
            if (!Enum.TryParse<ProtectionMode>(protection, out var chosen) || !Enum.IsDefined(chosen))
                return await InterventionFailureAsync(id, StatusCodes.Status422UnprocessableEntity,
                    "Choisissez la protection du service avant l'arrêt : maintenance ou suspension.", verb, ct);
            if (chosen == ProtectionMode.Maintenance)
            {
                maintenance = TimeSpan.FromMinutes(durationMinutes ?? 0);
                if (maintenance < ServiceModes.MinMaintenance || maintenance > ServiceModes.MaxMaintenance)
                    return await InterventionFailureAsync(id, StatusCodes.Status422UnprocessableEntity, "La maintenance dure de 5 minutes à 7 jours.", verb, ct);
            }
            guard = chosen;
        }
        // Restauration non rapprochée (REQ-OPS04) ou worker arrêté : la commande ne serait pas envoyée, la protection appliquée pour rien.
        if (await db.RecoverySinceAsync(ct) is not null)
            return await InterventionFailureAsync(id, StatusCodes.Status503ServiceUnavailable,
                "Commande impossible : instance restaurée, commandes suspendues jusqu'au rapprochement par l'exploitant.", verb, ct);
        if (!await db.IsAliveAsync(clock.GetUtcNow(), ct))
            return await InterventionFailureAsync(id, StatusCodes.Status503ServiceUnavailable,
                "Commande impossible : le worker ne répond pas. Réessayez dans un instant.", verb, ct);
        return await EnqueueAsync(id, new InterventionRequest(verb, associationRevision, key, guard, maintenance), ct) switch
        {
            InterventionOutcome.Queued or InterventionOutcome.Replayed => Redirect($"/services/{id}?docker=queued"),
            InterventionOutcome.Missing => NotFound(),
            InterventionOutcome.KeyConflict => await InterventionFailureAsync(id, StatusCodes.Status409Conflict,
                "Cette confirmation a déjà servi à une autre commande : confirmez de nouveau.", null, ct),
            InterventionOutcome.Busy => await InterventionFailureAsync(id, StatusCodes.Status409Conflict,
                "Commande impossible : une opération Docker est déjà en cours ou indéterminée sur ce conteneur.", null, ct),
            _ => await InterventionFailureAsync(id, StatusCodes.Status409Conflict,
                "Le conteneur associé a changé entre-temps : vérifiez la cible et confirmez de nouveau.", null, ct),
        };
    }

    /// <summary>
    /// État d'une intervention et son libellé à l'écran, pour le suivi (spec §10.4) : la fiche se recharge quand le libellé
    /// change, y compris d'« En cours » à « Sans réponse ».
    /// </summary>
    [HttpGet("/api/interventions/{id:guid}")]
    public async Task<IActionResult> InterventionState(Guid id, CancellationToken ct)
    {
        var intervention = await db.Interventions.AsNoTracking().SingleOrDefaultAsync(i => i.Id == id, ct);
        Response.Headers.CacheControl = "no-store";
        return intervention is null ? NotFound()
            : Json(new { state = EnumNames<InterventionState>.Write(intervention.State), label = Ui.Intervention(intervention, clock.GetUtcNow()).Label });
    }

    /// <summary>
    /// Transaction de la mise en file, auditée avec le changement de mode d'une protection (REQ-SEC06, RM17). Une course
    /// perdue sur un index unique (clé d'idempotence, intervention bloquante) est requalifiée après coup : même clé, rejouée
    /// ou en conflit ; sinon conteneur occupé. Clé étrangère : liaison remplacée.
    /// </summary>
    private async Task<InterventionOutcome> EnqueueAsync(Guid id, InterventionRequest request, CancellationToken ct)
    {
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        var (outcome, intervention) = await db.EnqueueAsync(id, request, clock.GetUtcNow(), ct);
        if (outcome != InterventionOutcome.Queued)
            return outcome;
        if (db.ChangeTracker.Entries<Service>().Any(e => e.State == EntityState.Modified))
            Audit.Add(db, clock, ActorType.Admin, "service.mode", AuditOutcome.Success, HttpContext.TraceIdentifier, targetId: id);
        Audit.Add(db, clock, ActorType.Admin, "docker.intervention", AuditOutcome.Success, HttpContext.TraceIdentifier, targetId: intervention!.Id);
        try
        {
            await db.SaveChangesAsync(ct);
        }
        catch (DbUpdateException e) when (e.InnerException is PostgresException { SqlState: var state }
            && state is PostgresErrorCodes.UniqueViolation or PostgresErrorCodes.ForeignKeyViolation)
        {
            db.ChangeTracker.Clear();
            await tx.RollbackAsync(ct);
            if (await db.KnownAsync(id, request, ct) is { } known)
                return known.Outcome;
            return state == PostgresErrorCodes.UniqueViolation ? InterventionOutcome.Busy : InterventionOutcome.Stale;
        }
        await tx.CommitAsync(ct);
        return outcome;
    }

    /// <summary>Refus audité (REQ-SEC06) et affiché sur la fiche ; une confirmation incomplète est reproposée avec une nouvelle clé.</summary>
    private async Task<IActionResult> InterventionFailureAsync(Guid id, int status, string message, InterventionAction? confirm, CancellationToken ct)
    {
        db.ChangeTracker.Clear();
        var service = await db.Services.AsNoTracking().FirstOrDefaultAsync(s => s.Id == id, ct);
        if (service is null)
            return NotFound();
        Audit.Add(db, clock, ActorType.Admin, "docker.intervention", AuditOutcome.Denied, HttpContext.TraceIdentifier, targetId: id);
        await db.SaveChangesAsync(ct);
        Response.StatusCode = status;
        var page = await PageAsync(null, service, "overview", ct) with { Error = message };
        return View("Index", confirm is { } action ? WithConfirm(page, action) : page);
    }

    /// <summary>Confirmation proposée seulement pour une liaison active que rien ne bloque.</summary>
    private static ServicesPage WithConfirm(ServicesPage page, InterventionAction action) =>
        page.Association is null || page.Blocked ? page : page with { Confirm = action, ConfirmKey = Guid.NewGuid() };
}
