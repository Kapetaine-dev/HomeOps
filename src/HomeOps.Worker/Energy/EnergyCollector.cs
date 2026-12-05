using HomeOps.Data;
using HomeOps.Data.Energy;
using Microsoft.EntityFrameworkCore;

namespace HomeOps.Worker.Energy;

/// <summary>
/// Relevé de la source active du mode du déploiement toutes les 60 s (REQ-E02). Une autre prise répondant à l'adresse donne
/// un relevé en erreur (IDENTITY_CHANGED), sans recevoir le mot de passe : seul l'enregistrement des réglages ouvre une autre source.
/// </summary>
public sealed class EnergyCollector(IServiceScopeFactory scopes, ShellyClient shelly, PlugPassword password, EnergySettings settings,
    TimeProvider clock, ILogger<EnergyCollector> logger) : PeriodicService(scopes, clock, logger, Sources.Period, "Relevé énergétique")
{
    internal override async Task RunAsync(HomeOpsDbContext db, CancellationToken ct)
    {
        if (await db.EnergySources.AsNoTracking().SingleOrDefaultAsync(s => s.Enabled && s.Kind == settings.Kind, ct) is not { Address: { } address } source)
            return;
        var sample = password.TryReveal(source.CredentialProtected, out var secret)
            ? (await shelly.ReadAsync(address, secret, source.DeviceIdentity, ct)).Sample
            : new(Clock.GetUtcNow(), null, null, EnergyErrors.CredentialUnreadable);
        await db.RecordAsync(source.Id, sample, ct);
    }
}
