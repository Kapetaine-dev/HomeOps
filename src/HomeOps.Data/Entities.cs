namespace HomeOps.Data;

// Instance et accès

public class InstanceSettings
{
    public short Id { get; set; } = 1;
    public DateTimeOffset? InitializedAt { get; set; }
    public string Timezone { get; set; } = null!;
    public string? NotificationEmail { get; set; }
    public Theme ThemeDefault { get; set; }
    public bool ReduceMotion { get; set; }
    public int DefaultIntervalSeconds { get; set; }
    public int DefaultTimeoutSeconds { get; set; }
    public short DefaultFailThreshold { get; set; }
    public short DefaultSuccessThreshold { get; set; }
    public short TlsWarningDays { get; set; }
    /// <summary>Mode de récupération posé par la restauration (REQ-OPS04) : ni commande ni courriel jusqu'à sa levée.</summary>
    public DateTimeOffset? RecoverySince { get; set; }
    public uint Version { get; set; }
}

public class AdminAccount
{
    public short Id { get; set; } = 1;
    public required string Login { get; set; }
    public required string NormalizedLogin { get; set; }
    public required string PasswordHash { get; set; }
    public int FailedLoginCount { get; set; }
    public DateTimeOffset? LockoutUntil { get; set; }
    public DateTimeOffset CreatedAt { get; set; }
    public DateTimeOffset? LastSuccessfulLoginAt { get; set; }
}

public class AuthSession
{
    public required byte[] IdHash { get; set; }
    public PrincipalType PrincipalType { get; set; }
    public short? AdminAccountId { get; set; }
    public string? CredentialVersion { get; set; }
    public DateTimeOffset CreatedAt { get; set; }
    public DateTimeOffset LastSeenAt { get; set; }
    public DateTimeOffset ExpiresAt { get; set; }
    public DateTimeOffset AbsoluteExpiresAt { get; set; }
    public DateTimeOffset? RevokedAt { get; set; }
}

// Supervision

public class Service
{
    public Guid Id { get; set; }
    public required string Name { get; set; }
    public required string NormalizedName { get; set; }
    public required string Address { get; set; }
    public string? Description { get; set; }
    public string? TroubleshootingNotes { get; set; }
    public ServiceMode Mode { get; set; }
    public int ModeRevision { get; set; }
    public uint Version { get; set; }
}

public class Probe
{
    public Guid Id { get; set; }
    public Guid ServiceId { get; set; }
    public required string Name { get; set; }
    public ProbeType Type { get; set; }
    public required string Target { get; set; }
    public int? Port { get; set; }
    public string? Sni { get; set; }
    public int IntervalSeconds { get; set; }
    public int TimeoutSeconds { get; set; }
    public short? ExpectedStatus { get; set; }
    public short FailThreshold { get; set; }
    public short SuccessThreshold { get; set; }
    public int Revision { get; set; }
    public DateTimeOffset? RetiredAt { get; set; }
    public DateTimeOffset? NextDueAt { get; set; }
}

public class ProbeResult
{
    public Guid Id { get; set; }
    public Guid ExecutionId { get; set; }
    public Guid ProbeId { get; set; }
    public int ProbeRevision { get; set; }
    public int ModeRevision { get; set; }
    public DateTimeOffset StartedAt { get; set; }
    public DateTimeOffset ObservedAt { get; set; }
    public int DurationMs { get; set; }
    public ProbeOutcome Outcome { get; set; }
    public string? ErrorCode { get; set; }
    public short? HttpStatus { get; set; }
    public DateTimeOffset? TlsNotAfter { get; set; }
    public string? Fingerprint { get; set; }
}

public class ProbeState
{
    public Guid ProbeId { get; set; }
    public int FailStreak { get; set; }
    public int SuccessStreak { get; set; }
    public DateTimeOffset? FirstFailureAt { get; set; }
    public Guid? LastAppliedResultId { get; set; }
    public HealthState HealthState { get; set; }
    public string? TlsEpisodeFingerprint { get; set; }
    public DateTimeOffset? TlsEpisodeStartedAt { get; set; }
    public DateTimeOffset? TlsNotifiedAt { get; set; }
}

public class CheckRequest
{
    public Guid Id { get; set; }
    public Guid ProbeId { get; set; }
    public Guid IdempotencyKey { get; set; }
    public DateTimeOffset RequestedAt { get; set; }
    public CheckRequestState State { get; set; }
    public Guid? ResultId { get; set; }
}

// Incidents et notifications

public class Incident
{
    public Guid Id { get; set; }
    public Guid ProbeId { get; set; }
    public int ProbeRevision { get; set; }
    public required string TargetSnapshot { get; set; }
    public ProbeType TypeSnapshot { get; set; }
    public IncidentStatus Status { get; set; }
    public DateTimeOffset FirstFailureAt { get; set; }
    public DateTimeOffset OpenedAt { get; set; }
    public DateTimeOffset? AcknowledgedAt { get; set; }
    public DateTimeOffset? ResolvedAt { get; set; }
    public DateTimeOffset? ClosedAt { get; set; }
    public ClosureReason? ClosureReason { get; set; }
}

public class IncidentNote
{
    public Guid Id { get; set; }
    public Guid IncidentId { get; set; }
    public DateTimeOffset CreatedAt { get; set; }
    public required string Text { get; set; }
}

public class Notification
{
    public Guid Id { get; set; }
    public required string EventKey { get; set; }
    public required string Recipient { get; set; }
    public NotificationType Type { get; set; }
    public Guid? ProbeId { get; set; }
    public Guid? IncidentId { get; set; }
    public NotificationState State { get; set; }
    public short Attempts { get; set; }
    public DateTimeOffset? NextAttemptAt { get; set; }
    public string? MessageId { get; set; }
    public string? LastError { get; set; }
    public DateTimeOffset CreatedAt { get; set; }
}

// Exploitation

public class Maintenance
{
    public Guid Id { get; set; }
    public Guid ServiceId { get; set; }
    public DateTimeOffset StartedAt { get; set; }
    public DateTimeOffset EndsAt { get; set; }
    public DateTimeOffset? EndedAt { get; set; }
    public string? Reason { get; set; }
}

public class DockerAssociation
{
    public Guid Id { get; set; }
    public Guid ServiceId { get; set; }
    public required string ConnectorId { get; set; }
    public required string ContainerId { get; set; }
    public int Revision { get; set; }
    public DateTimeOffset ActiveFrom { get; set; }
    public DateTimeOffset? InactiveAt { get; set; }
    public DockerState? LastState { get; set; }
    public DateTimeOffset? LastObservedAt { get; set; }
}

/// <summary>
/// Vérification d'un conteneur demandée par le Web avant une association (SRV-03) : seul le worker joint le connecteur.
/// DONE : réponse du connecteur, autorisé (état observé) ou refusé (code) ; FAILED : pas de réponse exploitable.
/// </summary>
public class ContainerCheck
{
    public Guid Id { get; set; }
    public required string ContainerId { get; set; }
    public DateTimeOffset RequestedAt { get; set; }
    public ContainerCheckState State { get; set; }
    public string? ConnectorId { get; set; }
    public string? ResultCode { get; set; }
    public DockerState? ObservedState { get; set; }
    public DateTimeOffset? ObservedAt { get; set; }
}

public class Intervention
{
    public Guid Id { get; set; }
    public Guid AssociationId { get; set; }
    public required string ConnectorId { get; set; }
    public required string ContainerId { get; set; }
    public Guid IdempotencyKey { get; set; }
    public required byte[] RequestHash { get; set; }
    public InterventionAction Action { get; set; }
    public ProtectionMode? ProtectionSnapshot { get; set; }
    public InterventionState State { get; set; }
    public DateTimeOffset RequestedAt { get; set; }
    public DateTimeOffset? DispatchedAt { get; set; }
    public DateTimeOffset? CompletedAt { get; set; }
    public string? ResultCode { get; set; }
    public DateTimeOffset? LockReleasedAt { get; set; }
    public string? LockReleaseReason { get; set; }
    public string? VerifiedBy { get; set; }
}

// Énergie

public class EnergySource
{
    public Guid Id { get; set; }
    public required string DeviceIdentity { get; set; }
    public EnergySourceKind Kind { get; set; }
    public bool Enabled { get; set; }
    public string? Address { get; set; }
    public byte[]? CredentialProtected { get; set; }
    public DateTimeOffset ConfiguredAt { get; set; }
    public decimal? TariffEurPerKwh { get; set; }
    public decimal? MaxPowerW { get; set; }
}

/// <summary>
/// Test d'une prise demandé par le Web (ENE-01) : seul le worker la joint. DONE : identité et puissance lues ; FAILED : code
/// du lecteur. Le mot de passe candidat, chiffré, est effacé dès la réponse ; rien n'entre dans l'historique.
/// </summary>
public class EnergyCheck
{
    public Guid Id { get; set; }
    public required string Address { get; set; }
    public byte[]? CredentialProtected { get; set; }
    public DateTimeOffset RequestedAt { get; set; }
    public EnergyCheckState State { get; set; }
    public string? ResultCode { get; set; }
    public string? DeviceIdentity { get; set; }
    public decimal? PowerW { get; set; }
}

public class EnergyEpoch
{
    public Guid Id { get; set; }
    public Guid SourceId { get; set; }
    public DateTimeOffset StartedAt { get; set; }
    public DateTimeOffset? EndedAt { get; set; }
    public EpochReason Reason { get; set; }
}

public class EnergyReading
{
    public Guid Id { get; set; }
    public Guid SourceId { get; set; }
    public Guid? EpochId { get; set; }
    public DateTimeOffset ObservedAt { get; set; }
    public decimal? PowerW { get; set; }
    public decimal? TotalWh { get; set; }
    public ReadingQuality Quality { get; set; }
    public string? ErrorCode { get; set; }
}

public class EnergyInterval
{
    public Guid Id { get; set; }
    public Guid SourceId { get; set; }
    public Guid EpochId { get; set; }
    public Guid StartReadingId { get; set; }
    public Guid EndReadingId { get; set; }
    public DateTimeOffset StartAt { get; set; }
    public DateTimeOffset EndAt { get; set; }
    public decimal DeltaWh { get; set; }
    public IntervalQuality Quality { get; set; }
    public bool IsContinuous { get; set; }
}

// Journalisation et santé

public class AuditEvent
{
    public Guid Id { get; set; }
    public DateTimeOffset OccurredAt { get; set; }
    public ActorType ActorType { get; set; }
    public string? ActorId { get; set; }
    public required string Action { get; set; }
    public Guid? TargetId { get; set; }
    public AuditOutcome Outcome { get; set; }
    public string? CorrelationId { get; set; }
}

public class WorkerHeartbeat
{
    public required string WorkerId { get; set; }
    public DateTimeOffset LastSeenAt { get; set; }
    public int LoopLagMs { get; set; }
    public required string SchemaVersion { get; set; }
    public WorkerStatus Status { get; set; }
}
