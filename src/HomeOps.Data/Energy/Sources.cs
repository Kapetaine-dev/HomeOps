using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;

namespace HomeOps.Data.Energy;

/// <summary>
/// Mode des sources fixé au déploiement (spec §12.4, §18.2) : HomeOps:Energy:Simulated, refusé hors du lab. Une source
/// simulée lit le simulateur PM1 du lab ; ses relevés restent séparés de ceux d'une prise réelle (REQ-E09).
/// </summary>
public sealed record EnergySettings(EnergySourceKind Kind)
{
    /// <summary>Usage Data Protection propre au mot de passe de la prise : le Web le chiffre, le worker le déchiffre.</summary>
    public const string CredentialPurpose = "HomeOps.Energy.Credential";

    public static EnergySettings From(IConfiguration configuration)
    {
        var value = configuration["HomeOps:Energy:Simulated"]?.Trim();
        var simulated = string.IsNullOrEmpty(value) ? false : bool.TryParse(value, out var parsed) ? parsed : throw Invalid("true ou false");
        if (simulated && configuration["HomeOps:Environment"]?.Trim() is not "lab")
            throw Invalid("false : la simulation n'est admise que dans le lab (HomeOps:Environment=lab)");
        return new(simulated ? EnergySourceKind.Simulated : EnergySourceKind.Real);
    }

    private static FormatException Invalid(string expected) => new($"HomeOps:Energy:Simulated est invalide : attendu {expected}.");
}

/// <summary>
/// Codes d'échec propres à la prise, sur un relevé ERROR ou un test FAILED ; les échecs réseau gardent les codes des sondes
/// (ProbeErrors) et les mesures refusées ceux de Readings.
/// </summary>
public static class EnergyErrors
{
    public const string AuthRequired = "AUTH_REQUIRED";
    public const string AuthFailed = "AUTH_FAILED";
    public const string AuthUnsupported = "AUTH_UNSUPPORTED";
    public const string BodyTooLarge = "BODY_TOO_LARGE";
    public const string JsonInvalid = "JSON_INVALID";
    public const string DeviceError = "DEVICE_ERROR";
    public const string IdentityChanged = "IDENTITY_CHANGED";
    public const string CredentialUnreadable = "CREDENTIAL_UNREADABLE";
    public const string Expired = "EXPIRED";
}

/// <summary>Configuration saisie dans les Réglages (§12.4) ; Credential est le mot de passe chiffré à conserver.</summary>
public sealed record SourceSettings(bool Enabled, string? Address, byte[]? Credential, decimal? TariffEurPerKwh, decimal? MaxPowerW);

public enum SourceChange { Stale, Saved, Created, Disabled }

/// <summary>
/// Source énergétique (ENE-01, REQ-E01) : au plus une active ; une autre prise (identité lue par le worker) ou un autre mode
/// ouvre une nouvelle source, sans rattacher son compteur à l'ancienne. Désactiver arrête les lectures et garde l'historique.
/// </summary>
public static class Sources
{
    /// <summary>Lecture toutes les 60 s (REQ-E02), délai de 5 s (§7.3).</summary>
    public static readonly TimeSpan Period = TimeSpan.FromSeconds(60), Timeout = TimeSpan.FromSeconds(5);

    /// <summary>Attente maximale d'un test par le Web ; le worker clôt sans appel une demande plus ancienne.</summary>
    public static readonly TimeSpan Wait = TimeSpan.FromSeconds(8);
    private static readonly TimeSpan Poll = TimeSpan.FromMilliseconds(250);

    /// <summary>Hôte de la prise, nom ou adresse IP sans schéma, port ni chemin (API locale sur le port 80) ; null s'il est invalide.</summary>
    public static string? ParseAddress(string? value)
    {
        var host = value?.Trim().Trim('[', ']') ?? "";
        return host.Length is >= 1 and <= 253 && Uri.CheckHostName(host) is UriHostNameType.Dns or UriHostNameType.IPv4 or UriHostNameType.IPv6
            ? host : null;
    }

    /// <summary>Configuration affichée : la source active, sinon la dernière configurée.</summary>
    public static Task<EnergySource?> LatestAsync(this HomeOpsDbContext db, CancellationToken ct) => Latest(db.EnergySources.AsNoTracking()).FirstOrDefaultAsync(ct);

    /// <summary>Révision de la configuration : date de sa dernière modification, 0 sans source.</summary>
    public static long Revision(this EnergySource? source) => source?.ConfiguredAt.UtcTicks ?? 0;

    /// <summary>
    /// Demande au worker de tester la prise et attend sa réponse, hors de toute transaction ; sans réponse dans le délai, la
    /// demande est close (FAILED, EXPIRED) et le mot de passe candidat effacé. Rien n'entre dans l'historique.
    /// </summary>
    public static async Task<EnergyCheck> CheckAsync(this HomeOpsDbContext db, string address, byte[]? credential, TimeProvider clock, CancellationToken ct)
    {
        var id = Guid.CreateVersion7();
        db.EnergyChecks.Add(new EnergyCheck { Id = id, Address = address, CredentialProtected = credential, RequestedAt = clock.GetUtcNow() });
        await db.SaveChangesAsync(ct);
        var started = clock.GetTimestamp();
        while (clock.GetElapsedTime(started) < Wait)
        {
            await Task.Delay(Poll, clock, ct);
            var check = await db.EnergyChecks.AsNoTracking().SingleAsync(c => c.Id == id, ct);
            if (check.State != EnergyCheckState.Pending)
                return check;
        }
        await db.EnergyChecks.Where(c => c.Id == id && c.State == EnergyCheckState.Pending).ExpireAsync(ct);
        return await db.EnergyChecks.AsNoTracking().SingleAsync(c => c.Id == id, ct);
    }

    /// <summary>Clôt des tests sans réponse : FAILED, EXPIRED, mot de passe candidat effacé.</summary>
    public static Task<int> ExpireAsync(this IQueryable<EnergyCheck> checks, CancellationToken ct) => checks.ExecuteUpdateAsync(u => u
        .SetProperty(c => c.State, EnergyCheckState.Failed).SetProperty(c => c.ResultCode, EnergyErrors.Expired)
        .SetProperty(c => c.CredentialProtected, (byte[]?)null), ct);

    /// <summary>
    /// Enregistre la configuration si elle n'a pas changé depuis sa lecture (révision), avec sa trace d'audit. Activée, elle
    /// s'applique à la source de cette identité et de ce mode, reprise si elle existe, créée sinon ; l'ancienne source active
    /// est désactivée. Désactivée, elle s'applique à la source affichée. Les sources sont verrouillées dans l'ordre de la purge,
    /// la ligne des réglages sérialise les enregistrements.
    /// </summary>
    public static async Task<SourceChange> SaveSourceAsync(this HomeOpsDbContext db, SourceSettings settings, string? identity, EnergySourceKind kind,
        long revision, TimeProvider clock, string? correlationId, CancellationToken ct)
    {
        if (settings.Enabled && identity is null)
            throw new ArgumentNullException(nameof(identity), "Une source activée exige l'identité lue sur la prise.");
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        await db.Database.ExecuteSqlRawAsync("SELECT 1 FROM instance_settings WHERE id = 1 FOR UPDATE", ct);
        await db.Database.ExecuteSqlRawAsync("SELECT 1 FROM energy_source ORDER BY id FOR UPDATE", ct);
        var shown = await Latest(db.EnergySources).FirstOrDefaultAsync(ct);
        if (shown.Revision() != revision)
            return SourceChange.Stale;
        var now = clock.GetUtcNow().ToMicroseconds();
        var active = shown is { Enabled: true } ? shown : null;
        var change = SourceChange.Saved;
        var changed = shown;
        if (!settings.Enabled)
        {
            if (shown is not null)
            {
                change = shown.Enabled ? SourceChange.Disabled : SourceChange.Saved;
                Apply(shown, settings, now);
            }
        }
        else
        {
            var target = active is not null && active.DeviceIdentity == identity && active.Kind == kind ? active
                : await Latest(db.EnergySources.Where(s => s.DeviceIdentity == identity && s.Kind == kind)).FirstOrDefaultAsync(ct);
            if (active is not null && active != target)
            {
                (active.Enabled, active.ConfiguredAt) = (false, now);
                await db.SaveChangesAsync(ct); // libère l'index unique des sources actives
            }
            if (target is null)
            {
                target = db.EnergySources.Add(new EnergySource { Id = Guid.CreateVersion7(), DeviceIdentity = identity!, Kind = kind }).Entity;
                change = SourceChange.Created;
            }
            Apply(target, settings, now);
            changed = target;
        }
        Audit.Add(db, clock, ActorType.Admin, "settings.energy", AuditOutcome.Success, correlationId, now, changed?.Id);
        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);
        return change;
    }

    private static void Apply(EnergySource source, SourceSettings settings, DateTimeOffset now)
    {
        (source.Enabled, source.Address, source.CredentialProtected) = (settings.Enabled, settings.Address, settings.Credential);
        (source.TariffEurPerKwh, source.MaxPowerW, source.ConfiguredAt) = (settings.TariffEurPerKwh, settings.MaxPowerW, now);
    }

    /// <summary>La source active d'abord : réactiver une ancienne source la date comme celle qu'elle remplace.</summary>
    private static IQueryable<EnergySource> Latest(IQueryable<EnergySource> sources) =>
        sources.OrderByDescending(s => s.Enabled).ThenByDescending(s => s.ConfiguredAt).ThenByDescending(s => s.Id);
}
