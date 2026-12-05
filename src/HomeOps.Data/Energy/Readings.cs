using Microsoft.EntityFrameworkCore;

namespace HomeOps.Data.Energy;

/// <summary>
/// Mesure lue sur la prise (PM1.GetStatus : apower en W, aenergy.total en Wh) ou échec de lecture. Les valeurs restent
/// brutes : leur validation appartient au domaine. ErrorCode signale un échec de transport ou une erreur du compteur.
/// </summary>
public sealed record EnergySample(DateTimeOffset ObservedAt, double? PowerW, double? TotalWh, string? ErrorCode = null);

/// <summary>État actuel : dernier relevé valide daté ; périmé si le dernier relevé n'est pas valide ou trop ancien.</summary>
public sealed record EnergyNow(decimal? PowerW, DateTimeOffset? ObservedAt, bool IsStale);

/// <summary>
/// Ingestion des relevés (spec §11.2, §11.3, REQ-E03 à REQ-E05). Le premier relevé valide d'une source ouvre une époque de
/// référence ; une baisse du compteur ouvre une nouvelle époque sans delta ; deux relevés valides successifs d'une même
/// époque forment un intervalle, écarté des sommes s'il dépasse la puissance maximale × durée + 10 %.
/// </summary>
public static class Readings
{
    public const string Incomplete = "INCOMPLETE";
    public const string OutOfRange = "OUT_OF_RANGE";

    /// <summary>Continuité de collecte : 2 × 60 s + 5 s, comme le seuil de fraîcheur.</summary>
    public static readonly TimeSpan Continuity = TimeSpan.FromSeconds(125);

    private const decimal PlausibilityMargin = 1.1m;
    private const int ErrorCodeLength = 64;                // varchar(64)
    private const decimal PowerLimit = 10_000_000m;        // numeric(10,3)
    private const decimal TotalLimit = 100_000_000_000m;   // numeric(14,3)

    /// <summary>
    /// Enregistre un relevé de la source active, daté en UTC à la microseconde (précision de timestamptz). Renvoie null, sans
    /// rien écrire, si la source n'est pas active ou si le relevé n'est pas postérieur au dernier enregistré (doublon temporel,
    /// horloge revenue en arrière).
    /// </summary>
    public static async Task<EnergyReading?> RecordAsync(this HomeOpsDbContext db, Guid sourceId, EnergySample sample, CancellationToken ct)
    {
        sample = sample with { ObservedAt = sample.ObservedAt.ToMicroseconds() };
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        var source = await db.EnergySources.FromSqlInterpolated($"SELECT * FROM energy_source WHERE id = {sourceId} FOR UPDATE")
            .AsNoTracking().SingleOrDefaultAsync(ct);
        var last = await db.EnergyReadings.AsNoTracking().Where(r => r.SourceId == sourceId)
            .OrderByDescending(r => r.ObservedAt).FirstOrDefaultAsync(ct);
        if (source is not { Enabled: true } || last is not null && sample.ObservedAt <= last.ObservedAt)
            return null;

        var epoch = await db.EnergyEpochs.SingleOrDefaultAsync(e => e.SourceId == sourceId && e.EndedAt == null, ct);
        var reading = Classify(sample);
        reading.SourceId = sourceId;
        reading.EpochId = epoch?.Id;
        if (reading.Quality == ReadingQuality.Valid)
        {
            var reference = epoch is null ? null : await db.EnergyReadings.AsNoTracking()
                .Where(r => r.SourceId == sourceId && r.EpochId == epoch.Id && r.Quality == ReadingQuality.Valid)
                .OrderByDescending(r => r.ObservedAt).FirstOrDefaultAsync(ct);
            if (epoch is null || reference is not null && reading.TotalWh < reference.TotalWh)
            {
                if (epoch is not null)
                {
                    epoch.EndedAt = sample.ObservedAt;
                    await db.SaveChangesAsync(ct);
                }
                var next = new EnergyEpoch
                {
                    Id = Guid.CreateVersion7(), SourceId = sourceId, StartedAt = sample.ObservedAt,
                    Reason = epoch is null ? EpochReason.FirstReference : EpochReason.CounterReset,
                };
                db.EnergyEpochs.Add(next);
                reading.EpochId = next.Id;
            }
            else if (reference is not null)
                db.EnergyIntervals.Add(Interval(source, reference, reading, continuous: last!.Id == reference.Id));
        }
        db.EnergyReadings.Add(reading);
        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);
        return reading;
    }

    /// <summary>Valeur actuelle (§11.4 « Pas de réponse ») : jamais un zéro injecté, l'ancien relevé reste daté.</summary>
    public static async Task<EnergyNow> CurrentAsync(this HomeOpsDbContext db, Guid sourceId, DateTimeOffset now, CancellationToken ct)
    {
        var readings = db.EnergyReadings.AsNoTracking().Where(r => r.SourceId == sourceId).OrderByDescending(r => r.ObservedAt);
        var latest = await readings.FirstOrDefaultAsync(ct);
        var valid = latest?.Quality == ReadingQuality.Valid ? latest
            : await readings.FirstOrDefaultAsync(r => r.Quality == ReadingQuality.Valid, ct);
        return new EnergyNow(valid?.PowerW, valid?.ObservedAt,
            latest?.Quality != ReadingQuality.Valid || now - latest.ObservedAt > Continuity);
    }

    /// <summary>Date UTC à la microseconde, précision de timestamptz.</summary>
    internal static DateTimeOffset ToMicroseconds(this DateTimeOffset at) =>
        new(at.UtcTicks - at.UtcTicks % TimeSpan.TicksPerMicrosecond, TimeSpan.Zero);

    /// <summary>Qualité d'une mesure (REQ-E03) : valeurs arrondies au millième si valide, code sinon. Rien n'est écrit.</summary>
    public static EnergyReading Classify(EnergySample sample)
    {
        var reading = new EnergyReading { Id = Guid.CreateVersion7(), ObservedAt = sample.ObservedAt };
        if (sample.ErrorCode is not null)
            (reading.Quality, reading.ErrorCode) = (ReadingQuality.Error, sample.ErrorCode[..Math.Min(sample.ErrorCode.Length, ErrorCodeLength)]);
        else if (sample.PowerW is not { } power || sample.TotalWh is not { } total)
            (reading.Quality, reading.ErrorCode) = (ReadingQuality.Invalid, Incomplete);
        else if (Value(power, PowerLimit) is not { } powerW || Value(total, TotalLimit) is not { } totalWh)
            (reading.Quality, reading.ErrorCode) = (ReadingQuality.Invalid, OutOfRange);
        else
            (reading.Quality, reading.PowerW, reading.TotalWh) = (ReadingQuality.Valid, powerW, totalWh);
        return reading;
    }

    /// <summary>Valeur finie, positive ou nulle, arrondie au millième et stockable ; null sinon.</summary>
    private static decimal? Value(double value, decimal limit)
    {
        if (!double.IsFinite(value) || value < 0 || value >= (double)limit)
            return null;
        var result = Math.Round((decimal)value, 3);
        return result < limit ? result : null;
    }

    private static EnergyInterval Interval(EnergySource source, EnergyReading start, EnergyReading end, bool continuous)
    {
        var delta = end.TotalWh!.Value - start.TotalWh!.Value;
        var hours = (decimal)(end.ObservedAt - start.ObservedAt).Ticks / TimeSpan.TicksPerHour;
        return new EnergyInterval
        {
            Id = Guid.CreateVersion7(), SourceId = source.Id, EpochId = start.EpochId!.Value, StartReadingId = start.Id, EndReadingId = end.Id,
            StartAt = start.ObservedAt, EndAt = end.ObservedAt, DeltaWh = delta,
            Quality = source.MaxPowerW is not { } max || delta <= max * hours * PlausibilityMargin ? IntervalQuality.Valid : IntervalQuality.Implausible,
            IsContinuous = continuous && end.ObservedAt - start.ObservedAt <= Continuity,
        };
    }
}
