namespace HomeOps.Data;

public enum Theme { Light, Dark, Red }
public enum PrincipalType { Admin, Kiosk }
public enum ServiceMode { Normal, Maintenance, Suspended }
public enum ProbeType { Http, Tcp, Tls }
public enum ProbeOutcome { Pass, Fail, ErrorInternal }
public enum HealthState { Unknown, Up, Down }
public enum CheckRequestState { Pending, Running, Done, Failed }
public enum ContainerCheckState { Pending, Done, Failed }
public enum EnergyCheckState { Pending, Done, Failed }
public enum IncidentStatus { Open, Acknowledged, Resolved, Closed }
public enum ClosureReason { ConfigurationReplaced }
public enum NotificationType { IncidentOpened, IncidentResolved, TlsWarning, Test }
public enum NotificationState { Pending, Sent, Failed, Unknown, Canceled }
public enum DockerState { Created, Running, Paused, Restarting, Removing, Exited, Dead, Unknown }
public enum InterventionAction { Start, Stop, Restart }
public enum ProtectionMode { Maintenance, Suspended }
public enum InterventionState { Queued, Running, Succeeded, Failed, Unknown }
public enum EnergySourceKind { Real, Simulated }
public enum EpochReason { FirstReference, CounterReset }
public enum ReadingQuality { Valid, Invalid, Error }
public enum IntervalQuality { Valid, Implausible }
public enum ActorType { Admin, System, Operator, Anonymous }
public enum AuditOutcome { Success, Failure, Denied }
public enum WorkerStatus { Running, Degraded, Stopping }
