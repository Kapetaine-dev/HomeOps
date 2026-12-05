using HomeOps.Data;
using HomeOps.Data.Energy;
using Microsoft.EntityFrameworkCore;

namespace HomeOps.Worker.Energy;

/// <summary>
/// Tests de prise demandés par le Web (ENE-01), traités chaque seconde : DONE avec l'identité et la puissance lues, FAILED
/// avec le code d'échec. Rien n'entre dans l'historique ; le mot de passe candidat est effacé avec la réponse. Une demande que
/// le Web n'attend plus est close sans appel (FAILED, EXPIRED).
/// </summary>
public sealed class EnergyChecker(IServiceScopeFactory scopes, ShellyClient shelly, PlugPassword password, TimeProvider clock,
    ILogger<EnergyChecker> logger) : PeriodicService(scopes, clock, logger, TimeSpan.FromSeconds(1), "Test de la prise")
{
    private const int Batch = 5;

    internal override async Task RunAsync(HomeOpsDbContext db, CancellationToken ct)
    {
        var stale = Clock.GetUtcNow() - Sources.Wait;
        await db.EnergyChecks.Where(c => c.State == EnergyCheckState.Pending && c.RequestedAt < stale).ExpireAsync(ct);
        var pending = await db.EnergyChecks.AsNoTracking().Where(c => c.State == EnergyCheckState.Pending).OrderBy(c => c.RequestedAt)
            .Take(Batch).ToListAsync(ct);
        // Lectures en parallèle, écritures ensuite sur le seul contexte : une réponse arrivée après l'abandon du Web est ignorée.
        var results = await Task.WhenAll(pending.Select(c => TestAsync(c, ct)));
        foreach (var (check, (identity, power, code)) in pending.Zip(results))
            await db.EnergyChecks.Where(c => c.Id == check.Id && c.State == EnergyCheckState.Pending).ExecuteUpdateAsync(u => u
                .SetProperty(c => c.State, code is null ? EnergyCheckState.Done : EnergyCheckState.Failed)
                .SetProperty(c => c.ResultCode, code)
                .SetProperty(c => c.DeviceIdentity, code is null ? identity : null)
                .SetProperty(c => c.PowerW, code is null ? power : null)
                .SetProperty(c => c.CredentialProtected, (byte[]?)null), ct);
    }

    /// <summary>Lecture de la prise candidate, jugée comme un relevé (REQ-E03) : un compteur invalide fait échouer le test.</summary>
    private async Task<(string? Identity, decimal? PowerW, string? Code)> TestAsync(EnergyCheck check, CancellationToken ct)
    {
        if (!password.TryReveal(check.CredentialProtected, out var secret))
            return (null, null, EnergyErrors.CredentialUnreadable);
        var reading = await shelly.ReadAsync(check.Address, secret, null, ct);
        var quality = Readings.Classify(reading.Sample);
        return quality.Quality == ReadingQuality.Valid && reading.Identity is { } identity
            ? (identity, quality.PowerW, null) : (null, null, quality.ErrorCode ?? EnergyErrors.JsonInvalid);
    }
}
