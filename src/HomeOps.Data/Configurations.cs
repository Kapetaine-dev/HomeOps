using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace HomeOps.Data;

// Chaque configuration reprend MPD.sql : noms, types, valeurs par défaut, contrôles et index.
// Le test de parité (tests/HomeOps.Data.Tests) échoue au moindre écart.

internal sealed class InstanceSettingsConfig : IEntityTypeConfiguration<InstanceSettings>
{
    public void Configure(EntityTypeBuilder<InstanceSettings> b)
    {
        b.ToTable("instance_settings", t =>
        {
            t.HasCheckConstraint("ck_instance_settings_singleton", "id = 1");
            t.HasCheckConstraint("ck_instance_settings_email", @"notification_email !~ '[\r\n]'");
            t.HasCheckConstraint("ck_instance_settings_theme", "theme_default IN ('LIGHT', 'DARK', 'RED')");
            t.HasCheckConstraint("ck_instance_settings_interval", "default_interval_seconds BETWEEN 30 AND 3600");
            t.HasCheckConstraint("ck_instance_settings_timeout", "default_timeout_seconds BETWEEN 1 AND 15");
            t.HasCheckConstraint("ck_instance_settings_thresholds",
                "default_fail_threshold BETWEEN 1 AND 10 AND default_success_threshold BETWEEN 1 AND 10");
            t.HasCheckConstraint("ck_instance_settings_tls_warning", "tls_warning_days BETWEEN 1 AND 90");
        });
        b.HasKey(x => x.Id).HasName("pk_instance_settings");
        b.Property(x => x.Id).ValueGeneratedNever();
        b.Property(x => x.Timezone).HasMaxLength(64).HasDefaultValue("Europe/Paris");
        b.Property(x => x.NotificationEmail).HasMaxLength(254);
        b.Property(x => x.ThemeDefault).HasDefaultValue(Theme.Light);
        b.Property(x => x.ReduceMotion).HasDefaultValue(false);
        b.Property(x => x.DefaultIntervalSeconds).HasDefaultValue(60);
        b.Property(x => x.DefaultTimeoutSeconds).HasDefaultValue(5);
        b.Property(x => x.DefaultFailThreshold).HasDefaultValue((short)3);
        b.Property(x => x.DefaultSuccessThreshold).HasDefaultValue((short)2);
        b.Property(x => x.TlsWarningDays).HasDefaultValue((short)30);
        b.Property(x => x.Version).IsRowVersion();
    }
}

internal sealed class AdminAccountConfig : IEntityTypeConfiguration<AdminAccount>
{
    public void Configure(EntityTypeBuilder<AdminAccount> b)
    {
        b.ToTable("admin_account", t =>
        {
            t.HasCheckConstraint("ck_admin_account_singleton", "id = 1");
            t.HasCheckConstraint("ck_admin_account_failed_count", "failed_login_count >= 0");
        });
        b.HasKey(x => x.Id).HasName("pk_admin_account");
        b.Property(x => x.Id).ValueGeneratedNever();
        b.Property(x => x.Login).HasMaxLength(80);
        b.Property(x => x.NormalizedLogin).HasMaxLength(80);
        b.Property(x => x.FailedLoginCount).HasDefaultValue(0);
    }
}

internal sealed class AuthSessionConfig : IEntityTypeConfiguration<AuthSession>
{
    public void Configure(EntityTypeBuilder<AuthSession> b)
    {
        b.ToTable("auth_session", t =>
        {
            t.HasCheckConstraint("ck_auth_session_principal", "principal_type IN ('ADMIN', 'KIOSK')");
            t.HasCheckConstraint("ck_auth_session_admin", "(principal_type = 'ADMIN') = (admin_account_id IS NOT NULL)");
            t.HasCheckConstraint("ck_auth_session_kiosk", "(principal_type = 'KIOSK') = (credential_version IS NOT NULL)");
            t.HasCheckConstraint("ck_auth_session_expiry", "expires_at <= absolute_expires_at");
        });
        b.HasKey(x => x.IdHash).HasName("pk_auth_session");
        b.Property(x => x.IdHash).ValueGeneratedNever();
        b.Property(x => x.CredentialVersion).HasMaxLength(64);
        b.HasOne<AdminAccount>().WithMany().HasForeignKey(x => x.AdminAccountId)
            .HasConstraintName("fk_auth_session_admin_account").OnDelete(DeleteBehavior.Cascade);
        b.HasIndex(x => x.AbsoluteExpiresAt).HasDatabaseName("ix_auth_session_absolute_expires_at");
    }
}

internal sealed class ServiceConfig : IEntityTypeConfiguration<Service>
{
    public void Configure(EntityTypeBuilder<Service> b)
    {
        b.ToTable("service", t =>
        {
            t.HasCheckConstraint("ck_service_name", "name <> ''");
            t.HasCheckConstraint("ck_service_address", "address <> ''");
            t.HasCheckConstraint("ck_service_mode", "mode IN ('NORMAL', 'MAINTENANCE', 'SUSPENDED')");
        });
        b.HasKey(x => x.Id).HasName("pk_service");
        b.Property(x => x.Name).HasMaxLength(80);
        b.Property(x => x.NormalizedName).HasMaxLength(80);
        b.Property(x => x.Address).HasMaxLength(2048);
        b.Property(x => x.Description).HasMaxLength(500);
        b.Property(x => x.TroubleshootingNotes).HasMaxLength(10000);
        b.Property(x => x.Mode).HasDefaultValue(ServiceMode.Normal);
        b.Property(x => x.ModeRevision).HasDefaultValue(0);
        b.Property(x => x.Version).IsRowVersion();
        b.HasIndex(x => x.NormalizedName).IsUnique().HasDatabaseName("ix_service_normalized_name");
    }
}

internal sealed class ProbeConfig : IEntityTypeConfiguration<Probe>
{
    public void Configure(EntityTypeBuilder<Probe> b)
    {
        b.ToTable("probe", t =>
        {
            t.HasCheckConstraint("ck_probe_name", "name <> ''");
            t.HasCheckConstraint("ck_probe_type", "type IN ('HTTP', 'TCP', 'TLS')");
            t.HasCheckConstraint("ck_probe_target", "target <> ''");
            t.HasCheckConstraint("ck_probe_port",
                "(type = 'HTTP') = (port IS NULL) AND (port IS NULL OR port BETWEEN 1 AND 65535)");
            t.HasCheckConstraint("ck_probe_expected_status",
                "(type = 'HTTP') = (expected_status IS NOT NULL) AND (expected_status IS NULL OR expected_status BETWEEN 100 AND 599)");
            t.HasCheckConstraint("ck_probe_sni", "sni IS NULL OR type = 'TLS'");
            t.HasCheckConstraint("ck_probe_interval",
                "CASE type WHEN 'TLS' THEN interval_seconds BETWEEN 3600 AND 86400 ELSE interval_seconds BETWEEN 30 AND 3600 END");
            t.HasCheckConstraint("ck_probe_timeout", "timeout_seconds BETWEEN 1 AND 15 AND interval_seconds > timeout_seconds");
            t.HasCheckConstraint("ck_probe_thresholds", "fail_threshold BETWEEN 1 AND 10 AND success_threshold BETWEEN 1 AND 10");
        });
        b.HasKey(x => x.Id).HasName("pk_probe");
        b.Property(x => x.Name).HasMaxLength(80);
        b.Property(x => x.Target).HasMaxLength(2048);
        b.Property(x => x.Sni).HasMaxLength(253);
        b.Property(x => x.Revision).HasDefaultValue(1).IsConcurrencyToken();
        b.HasOne<Service>().WithMany().HasForeignKey(x => x.ServiceId)
            .HasConstraintName("fk_probe_service").OnDelete(DeleteBehavior.Cascade);
        b.HasIndex(x => x.ServiceId).HasDatabaseName("ix_probe_service_id");
        b.HasIndex(x => x.NextDueAt).HasDatabaseName("ix_probe_next_due_at").HasFilter("retired_at IS NULL");
    }
}

internal sealed class ProbeResultConfig : IEntityTypeConfiguration<ProbeResult>
{
    public void Configure(EntityTypeBuilder<ProbeResult> b)
    {
        b.ToTable("probe_result", t =>
        {
            t.HasCheckConstraint("ck_probe_result_outcome", "outcome IN ('PASS', 'FAIL', 'ERROR_INTERNAL')");
            t.HasCheckConstraint("ck_probe_result_duration", "duration_ms >= 0 AND observed_at >= started_at");
            t.HasCheckConstraint("ck_probe_result_http_status", "http_status BETWEEN 100 AND 599");
        });
        b.HasKey(x => x.Id).HasName("pk_probe_result");
        b.Property(x => x.ErrorCode).HasMaxLength(64);
        b.Property(x => x.Fingerprint).HasMaxLength(128);
        b.HasOne<Probe>().WithMany().HasForeignKey(x => x.ProbeId)
            .HasConstraintName("fk_probe_result_probe").OnDelete(DeleteBehavior.Cascade);
        b.HasIndex(x => x.ExecutionId).IsUnique().HasDatabaseName("ix_probe_result_execution_id");
        b.HasIndex(x => new { x.ProbeId, x.ObservedAt }).IsDescending(false, true)
            .HasDatabaseName("ix_probe_result_probe_id_observed_at");
    }
}

internal sealed class ProbeStateConfig : IEntityTypeConfiguration<ProbeState>
{
    public void Configure(EntityTypeBuilder<ProbeState> b)
    {
        b.ToTable("probe_state", t =>
        {
            t.HasCheckConstraint("ck_probe_state_streaks", "fail_streak >= 0 AND success_streak >= 0");
            t.HasCheckConstraint("ck_probe_state_health", "health_state IN ('UNKNOWN', 'UP', 'DOWN')");
            t.HasCheckConstraint("ck_probe_state_tls_episode",
                "(tls_episode_fingerprint IS NULL) = (tls_episode_started_at IS NULL)");
        });
        b.HasKey(x => x.ProbeId).HasName("pk_probe_state");
        b.Property(x => x.ProbeId).ValueGeneratedNever();
        b.Property(x => x.FailStreak).HasDefaultValue(0);
        b.Property(x => x.SuccessStreak).HasDefaultValue(0);
        b.Property(x => x.HealthState).HasDefaultValue(HealthState.Unknown);
        b.Property(x => x.TlsEpisodeFingerprint).HasMaxLength(128);
        b.HasOne<Probe>().WithOne().HasForeignKey<ProbeState>(x => x.ProbeId)
            .HasConstraintName("fk_probe_state_probe").OnDelete(DeleteBehavior.Cascade);
        b.HasOne<ProbeResult>().WithMany().HasForeignKey(x => x.LastAppliedResultId)
            .HasConstraintName("fk_probe_state_last_result").OnDelete(DeleteBehavior.SetNull);
        b.HasIndex(x => x.LastAppliedResultId).HasDatabaseName("ix_probe_state_last_applied_result_id")
            .HasFilter("last_applied_result_id IS NOT NULL");
    }
}

internal sealed class CheckRequestConfig : IEntityTypeConfiguration<CheckRequest>
{
    public void Configure(EntityTypeBuilder<CheckRequest> b)
    {
        b.ToTable("check_request", t =>
            t.HasCheckConstraint("ck_check_request_state", "state IN ('PENDING', 'RUNNING', 'DONE', 'FAILED')"));
        b.HasKey(x => x.Id).HasName("pk_check_request");
        b.Property(x => x.State).HasDefaultValue(CheckRequestState.Pending);
        b.HasOne<Probe>().WithMany().HasForeignKey(x => x.ProbeId)
            .HasConstraintName("fk_check_request_probe").OnDelete(DeleteBehavior.Cascade);
        b.HasOne<ProbeResult>().WithMany().HasForeignKey(x => x.ResultId)
            .HasConstraintName("fk_check_request_result").OnDelete(DeleteBehavior.SetNull);
        b.HasIndex(x => x.IdempotencyKey).IsUnique().HasDatabaseName("ix_check_request_idempotency_key");
        b.HasIndex(x => x.ProbeId).IsUnique().HasDatabaseName("ix_check_request_active")
            .HasFilter("state IN ('PENDING', 'RUNNING')");
        b.HasIndex(x => x.ResultId).HasDatabaseName("ix_check_request_result_id").HasFilter("result_id IS NOT NULL");
    }
}

internal sealed class IncidentConfig : IEntityTypeConfiguration<Incident>
{
    public void Configure(EntityTypeBuilder<Incident> b)
    {
        b.ToTable("incident", t =>
        {
            t.HasCheckConstraint("ck_incident_type_snapshot", "type_snapshot IN ('HTTP', 'TCP', 'TLS')");
            t.HasCheckConstraint("ck_incident_status", "status IN ('OPEN', 'ACKNOWLEDGED', 'RESOLVED', 'CLOSED')");
            t.HasCheckConstraint("ck_incident_active",
                "status NOT IN ('OPEN', 'ACKNOWLEDGED') OR (resolved_at IS NULL AND closed_at IS NULL)");
            t.HasCheckConstraint("ck_incident_open", "status <> 'OPEN' OR acknowledged_at IS NULL");
            t.HasCheckConstraint("ck_incident_acknowledged", "status <> 'ACKNOWLEDGED' OR acknowledged_at IS NOT NULL");
            t.HasCheckConstraint("ck_incident_resolved", "(status = 'RESOLVED') = (resolved_at IS NOT NULL)");
            t.HasCheckConstraint("ck_incident_closed",
                "(status = 'CLOSED') = (closed_at IS NOT NULL) AND (status = 'CLOSED') = (closure_reason IS NOT NULL)");
            t.HasCheckConstraint("ck_incident_closure_reason", "closure_reason IN ('CONFIGURATION_REPLACED')");
            t.HasCheckConstraint("ck_incident_dates",
                "first_failure_at <= opened_at AND (acknowledged_at IS NULL OR acknowledged_at >= opened_at) " +
                "AND (resolved_at IS NULL OR resolved_at >= opened_at) AND (closed_at IS NULL OR closed_at >= opened_at)");
        });
        b.HasKey(x => x.Id).HasName("pk_incident");
        b.Property(x => x.TargetSnapshot).HasMaxLength(2048);
        b.HasOne<Probe>().WithMany().HasForeignKey(x => x.ProbeId)
            .HasConstraintName("fk_incident_probe").OnDelete(DeleteBehavior.Cascade);
        b.HasIndex(x => x.ProbeId).IsUnique().HasDatabaseName("ix_incident_active")
            .HasFilter("status IN ('OPEN', 'ACKNOWLEDGED')");
        b.HasIndex(x => new { x.ProbeId, x.OpenedAt }).IsDescending(false, true).HasDatabaseName("ix_incident_probe_id");
    }
}

internal sealed class IncidentNoteConfig : IEntityTypeConfiguration<IncidentNote>
{
    public void Configure(EntityTypeBuilder<IncidentNote> b)
    {
        b.ToTable("incident_note", t => t.HasCheckConstraint("ck_incident_note_text", "text <> ''"));
        b.HasKey(x => x.Id).HasName("pk_incident_note");
        b.Property(x => x.Text).HasMaxLength(4000);
        b.HasOne<Incident>().WithMany().HasForeignKey(x => x.IncidentId)
            .HasConstraintName("fk_incident_note_incident").OnDelete(DeleteBehavior.Cascade);
        b.HasIndex(x => new { x.IncidentId, x.CreatedAt }).HasDatabaseName("ix_incident_note_incident_id");
    }
}

internal sealed class NotificationConfig : IEntityTypeConfiguration<Notification>
{
    public void Configure(EntityTypeBuilder<Notification> b)
    {
        b.ToTable("notification_outbox", t =>
        {
            t.HasCheckConstraint("ck_notification_outbox_recipient", @"recipient !~ '[\r\n]'");
            t.HasCheckConstraint("ck_notification_outbox_type",
                "type IN ('INCIDENT_OPENED', 'INCIDENT_RESOLVED', 'TLS_WARNING', 'TEST')");
            t.HasCheckConstraint("ck_notification_outbox_target",
                "CASE type WHEN 'TEST' THEN probe_id IS NULL AND incident_id IS NULL " +
                "WHEN 'TLS_WARNING' THEN probe_id IS NOT NULL AND incident_id IS NULL " +
                "ELSE probe_id IS NULL AND incident_id IS NOT NULL END");
            t.HasCheckConstraint("ck_notification_outbox_state",
                "state IN ('PENDING', 'SENT', 'FAILED', 'UNKNOWN', 'CANCELED')");
            t.HasCheckConstraint("ck_notification_outbox_pending", "state <> 'PENDING' OR next_attempt_at IS NOT NULL");
            t.HasCheckConstraint("ck_notification_outbox_attempts", "attempts BETWEEN 0 AND 3");
        });
        b.HasKey(x => x.Id).HasName("pk_notification_outbox");
        b.Property(x => x.EventKey).HasMaxLength(200);
        b.Property(x => x.Recipient).HasMaxLength(254);
        b.Property(x => x.State).HasDefaultValue(NotificationState.Pending);
        b.Property(x => x.Attempts).HasDefaultValue((short)0);
        b.Property(x => x.MessageId).HasMaxLength(255);
        b.Property(x => x.LastError).HasMaxLength(500);
        b.HasOne<Probe>().WithMany().HasForeignKey(x => x.ProbeId)
            .HasConstraintName("fk_notification_outbox_probe").OnDelete(DeleteBehavior.Cascade);
        b.HasOne<Incident>().WithMany().HasForeignKey(x => x.IncidentId)
            .HasConstraintName("fk_notification_outbox_incident").OnDelete(DeleteBehavior.Cascade);
        b.HasIndex(x => new { x.EventKey, x.Recipient }).IsUnique().HasDatabaseName("ix_notification_outbox_event_key_recipient");
        b.HasIndex(x => new { x.State, x.NextAttemptAt }).HasDatabaseName("ix_notification_outbox_dispatch");
        b.HasIndex(x => x.ProbeId).HasDatabaseName("ix_notification_outbox_probe_id").HasFilter("probe_id IS NOT NULL");
        b.HasIndex(x => x.IncidentId).HasDatabaseName("ix_notification_outbox_incident_id").HasFilter("incident_id IS NOT NULL");
    }
}

internal sealed class MaintenanceConfig : IEntityTypeConfiguration<Maintenance>
{
    public void Configure(EntityTypeBuilder<Maintenance> b)
    {
        b.ToTable("maintenance", t =>
        {
            t.HasCheckConstraint("ck_maintenance_duration",
                "ends_at - started_at BETWEEN interval '5 minutes' AND interval '7 days'");
            t.HasCheckConstraint("ck_maintenance_ended", "ended_at IS NULL OR ended_at >= started_at");
        });
        b.HasKey(x => x.Id).HasName("pk_maintenance");
        b.Property(x => x.Reason).HasMaxLength(500);
        b.HasOne<Service>().WithMany().HasForeignKey(x => x.ServiceId)
            .HasConstraintName("fk_maintenance_service").OnDelete(DeleteBehavior.Cascade);
        b.HasIndex(x => x.ServiceId).IsUnique().HasDatabaseName("ix_maintenance_active").HasFilter("ended_at IS NULL");
        b.HasIndex(x => new { x.ServiceId, x.StartedAt }).IsDescending(false, true).HasDatabaseName("ix_maintenance_service_id");
    }
}

internal sealed class DockerAssociationConfig : IEntityTypeConfiguration<DockerAssociation>
{
    public void Configure(EntityTypeBuilder<DockerAssociation> b)
    {
        b.ToTable("docker_association", t =>
        {
            t.HasCheckConstraint("ck_docker_association_container_id", "container_id ~ '^[0-9a-f]{64}$'");
            t.HasCheckConstraint("ck_docker_association_last_state",
                "last_state IN ('created', 'running', 'paused', 'restarting', 'removing', 'exited', 'dead', 'unknown')");
            t.HasCheckConstraint("ck_docker_association_validity", "inactive_at IS NULL OR inactive_at >= active_from");
        });
        b.HasKey(x => x.Id).HasName("pk_docker_association");
        b.HasAlternateKey(x => new { x.Id, x.ConnectorId, x.ContainerId }).HasName("ak_docker_association_container");
        b.Property(x => x.ConnectorId).HasMaxLength(100);
        b.Property(x => x.ContainerId).HasMaxLength(64);
        b.Property(x => x.Revision).HasDefaultValue(1).IsConcurrencyToken();
        b.HasOne<Service>().WithMany().HasForeignKey(x => x.ServiceId)
            .HasConstraintName("fk_docker_association_service").OnDelete(DeleteBehavior.Cascade);
        b.HasIndex(x => x.ServiceId).IsUnique().HasDatabaseName("ix_docker_association_service_active")
            .HasFilter("inactive_at IS NULL");
        b.HasIndex(x => new { x.ConnectorId, x.ContainerId }).IsUnique().HasDatabaseName("ix_docker_association_container_active")
            .HasFilter("inactive_at IS NULL");
    }
}

internal sealed class ContainerCheckConfig : IEntityTypeConfiguration<ContainerCheck>
{
    public void Configure(EntityTypeBuilder<ContainerCheck> b)
    {
        b.ToTable("container_check", t =>
        {
            t.HasCheckConstraint("ck_container_check_container_id", "container_id ~ '^[0-9a-f]{64}$'");
            t.HasCheckConstraint("ck_container_check_state", "state IN ('PENDING', 'DONE', 'FAILED')");
            t.HasCheckConstraint("ck_container_check_observed_state", "observed_state IN ('created', 'running', 'paused', 'restarting', 'removing', 'exited', 'dead', 'unknown')");
            t.HasCheckConstraint("ck_container_check_observed", "(observed_state IS NULL) = (observed_at IS NULL)");
            t.HasCheckConstraint("ck_container_check_outcome",
                "CASE state WHEN 'PENDING' THEN connector_id IS NULL AND result_code IS NULL AND observed_state IS NULL WHEN 'DONE' THEN connector_id IS NOT NULL AND (result_code IS NULL) = (observed_state IS NOT NULL) ELSE result_code IS NOT NULL AND observed_state IS NULL END");
        });
        b.HasKey(x => x.Id).HasName("pk_container_check");
        b.Property(x => x.ContainerId).HasMaxLength(64);
        b.Property(x => x.State).HasDefaultValue(ContainerCheckState.Pending);
        b.Property(x => x.ConnectorId).HasMaxLength(100);
        b.Property(x => x.ResultCode).HasMaxLength(64);
        b.HasIndex(x => x.RequestedAt).HasDatabaseName("ix_container_check_pending").HasFilter("state = 'PENDING'");
    }
}

internal sealed class InterventionConfig : IEntityTypeConfiguration<Intervention>
{
    public void Configure(EntityTypeBuilder<Intervention> b)
    {
        b.ToTable("intervention", t =>
        {
            t.HasCheckConstraint("ck_intervention_action", "action IN ('START', 'STOP', 'RESTART')");
            t.HasCheckConstraint("ck_intervention_protection",
                "CASE WHEN protection_snapshot IS NULL THEN action <> 'STOP' ELSE protection_snapshot IN ('MAINTENANCE', 'SUSPENDED') END");
            t.HasCheckConstraint("ck_intervention_state", "state IN ('QUEUED', 'RUNNING', 'SUCCEEDED', 'FAILED', 'UNKNOWN')");
            t.HasCheckConstraint("ck_intervention_completed", "(state IN ('SUCCEEDED', 'FAILED')) = (completed_at IS NOT NULL)");
            t.HasCheckConstraint("ck_intervention_lock_release",
                "(lock_released_at IS NULL) = (lock_release_reason IS NULL) " +
                "AND (lock_released_at IS NULL OR (state = 'UNKNOWN' AND verified_by IS NOT NULL))");
        });
        b.HasKey(x => x.Id).HasName("pk_intervention");
        b.Property(x => x.ConnectorId).HasMaxLength(100);
        b.Property(x => x.ContainerId).HasMaxLength(64);
        b.Property(x => x.State).HasDefaultValue(InterventionState.Queued);
        b.Property(x => x.ResultCode).HasMaxLength(64);
        b.Property(x => x.LockReleaseReason).HasMaxLength(500);
        b.Property(x => x.VerifiedBy).HasMaxLength(100);
        b.HasOne<DockerAssociation>().WithMany()
            .HasForeignKey(x => new { x.AssociationId, x.ConnectorId, x.ContainerId })
            .HasPrincipalKey(a => new { a.Id, a.ConnectorId, a.ContainerId })
            .HasConstraintName("fk_intervention_association").OnDelete(DeleteBehavior.Cascade);
        b.HasIndex(x => x.IdempotencyKey).IsUnique().HasDatabaseName("ix_intervention_idempotency_key");
        b.HasIndex(x => new { x.ConnectorId, x.ContainerId }).IsUnique().HasDatabaseName("ix_intervention_blocking")
            .HasFilter("state IN ('QUEUED', 'RUNNING') OR (state = 'UNKNOWN' AND lock_released_at IS NULL)");
        b.HasIndex(x => new { x.AssociationId, x.RequestedAt }).IsDescending(false, true)
            .HasDatabaseName("ix_intervention_association_id");
        b.HasIndex(x => x.RequestedAt).HasDatabaseName("ix_intervention_queued").HasFilter("state = 'QUEUED'");
    }
}

internal sealed class EnergySourceConfig : IEntityTypeConfiguration<EnergySource>
{
    public void Configure(EntityTypeBuilder<EnergySource> b)
    {
        b.ToTable("energy_source", t =>
        {
            t.HasCheckConstraint("ck_energy_source_kind", "kind IN ('REAL', 'SIMULATED')");
            t.HasCheckConstraint("ck_energy_source_tariff", "tariff_eur_per_kwh BETWEEN 0 AND 10");
            t.HasCheckConstraint("ck_energy_source_max_power", "max_power_w > 0 AND max_power_w < 'Infinity'");
            t.HasCheckConstraint("ck_energy_source_enabled", "NOT enabled OR (address IS NOT NULL AND max_power_w IS NOT NULL)");
        });
        b.HasKey(x => x.Id).HasName("pk_energy_source");
        b.Property(x => x.DeviceIdentity).HasMaxLength(128);
        b.Property(x => x.Enabled).HasDefaultValue(false);
        b.Property(x => x.Address).HasMaxLength(253);
        b.Property(x => x.TariffEurPerKwh).HasPrecision(6, 4);
        b.Property(x => x.MaxPowerW).HasPrecision(8, 2);
        b.HasIndex(x => x.Enabled).IsUnique().HasDatabaseName("ix_energy_source_enabled").HasFilter("enabled");
    }
}

internal sealed class EnergyCheckConfig : IEntityTypeConfiguration<EnergyCheck>
{
    public void Configure(EntityTypeBuilder<EnergyCheck> b)
    {
        b.ToTable("energy_check", t =>
        {
            t.HasCheckConstraint("ck_energy_check_state", "state IN ('PENDING', 'DONE', 'FAILED')");
            t.HasCheckConstraint("ck_energy_check_power", "power_w >= 0 AND power_w < 'Infinity'");
            t.HasCheckConstraint("ck_energy_check_outcome",
                "CASE state WHEN 'PENDING' THEN result_code IS NULL AND device_identity IS NULL AND power_w IS NULL WHEN 'DONE' THEN credential_protected IS NULL AND result_code IS NULL AND device_identity IS NOT NULL AND power_w IS NOT NULL ELSE credential_protected IS NULL AND result_code IS NOT NULL AND device_identity IS NULL AND power_w IS NULL END");
        });
        b.HasKey(x => x.Id).HasName("pk_energy_check");
        b.Property(x => x.Address).HasMaxLength(253);
        b.Property(x => x.State).HasDefaultValue(EnergyCheckState.Pending);
        b.Property(x => x.ResultCode).HasMaxLength(64);
        b.Property(x => x.DeviceIdentity).HasMaxLength(128);
        b.Property(x => x.PowerW).HasPrecision(10, 3);
        b.HasIndex(x => x.RequestedAt).HasDatabaseName("ix_energy_check_pending").HasFilter("state = 'PENDING'");
    }
}

internal sealed class EnergyEpochConfig : IEntityTypeConfiguration<EnergyEpoch>
{
    public void Configure(EntityTypeBuilder<EnergyEpoch> b)
    {
        b.ToTable("energy_epoch", t =>
        {
            t.HasCheckConstraint("ck_energy_epoch_reason", "reason IN ('FIRST_REFERENCE', 'COUNTER_RESET')");
            t.HasCheckConstraint("ck_energy_epoch_dates", "ended_at IS NULL OR ended_at >= started_at");
        });
        b.HasKey(x => x.Id).HasName("pk_energy_epoch");
        b.HasAlternateKey(x => new { x.Id, x.SourceId }).HasName("ak_energy_epoch_source");
        b.HasOne<EnergySource>().WithMany().HasForeignKey(x => x.SourceId)
            .HasConstraintName("fk_energy_epoch_source").OnDelete(DeleteBehavior.Restrict);
        b.HasIndex(x => x.SourceId).IsUnique().HasDatabaseName("ix_energy_epoch_current").HasFilter("ended_at IS NULL");
    }
}

internal sealed class EnergyReadingConfig : IEntityTypeConfiguration<EnergyReading>
{
    public void Configure(EntityTypeBuilder<EnergyReading> b)
    {
        b.ToTable("energy_reading", t =>
        {
            t.HasCheckConstraint("ck_energy_reading_values",
                "power_w >= 0 AND power_w < 'Infinity' AND total_wh >= 0 AND total_wh < 'Infinity'");
            t.HasCheckConstraint("ck_energy_reading_quality", "quality IN ('VALID', 'INVALID', 'ERROR')");
            t.HasCheckConstraint("ck_energy_reading_valid",
                "quality <> 'VALID' OR (epoch_id IS NOT NULL AND power_w IS NOT NULL AND total_wh IS NOT NULL)");
        });
        b.HasKey(x => x.Id).HasName("pk_energy_reading");
        b.Property(x => x.PowerW).HasPrecision(10, 3);
        b.Property(x => x.TotalWh).HasPrecision(14, 3);
        b.Property(x => x.ErrorCode).HasMaxLength(64);
        b.HasOne<EnergySource>().WithMany().HasForeignKey(x => x.SourceId)
            .HasConstraintName("fk_energy_reading_source").OnDelete(DeleteBehavior.Restrict);
        b.HasOne<EnergyEpoch>().WithMany()
            .HasForeignKey(x => new { x.EpochId, x.SourceId })
            .HasPrincipalKey(e => new { e.Id, e.SourceId })
            .HasConstraintName("fk_energy_reading_epoch").OnDelete(DeleteBehavior.Restrict);
        b.HasIndex(x => new { x.SourceId, x.ObservedAt }).IsUnique().HasDatabaseName("ix_energy_reading_source_id_observed_at");
        b.HasIndex(x => x.EpochId).HasDatabaseName("ix_energy_reading_epoch_id").HasFilter("epoch_id IS NOT NULL");
    }
}

internal sealed class EnergyIntervalConfig : IEntityTypeConfiguration<EnergyInterval>
{
    public void Configure(EntityTypeBuilder<EnergyInterval> b)
    {
        b.ToTable("energy_interval", t =>
        {
            t.HasCheckConstraint("ck_energy_interval_delta", "delta_wh >= 0 AND delta_wh < 'Infinity'");
            t.HasCheckConstraint("ck_energy_interval_quality", "quality IN ('VALID', 'IMPLAUSIBLE')");
            t.HasCheckConstraint("ck_energy_interval_bounds", "start_reading_id <> end_reading_id AND end_at > start_at");
        });
        b.HasKey(x => x.Id).HasName("pk_energy_interval");
        b.Property(x => x.DeltaWh).HasPrecision(14, 3);
        b.HasOne<EnergyEpoch>().WithMany()
            .HasForeignKey(x => new { x.EpochId, x.SourceId })
            .HasPrincipalKey(e => new { e.Id, e.SourceId })
            .HasConstraintName("fk_energy_interval_epoch").OnDelete(DeleteBehavior.Restrict);
        b.HasOne<EnergyReading>().WithMany().HasForeignKey(x => x.StartReadingId)
            .HasConstraintName("fk_energy_interval_start").OnDelete(DeleteBehavior.Restrict);
        b.HasOne<EnergyReading>().WithMany().HasForeignKey(x => x.EndReadingId)
            .HasConstraintName("fk_energy_interval_end").OnDelete(DeleteBehavior.Restrict);
        b.HasIndex(x => new { x.StartReadingId, x.EndReadingId }).IsUnique().HasDatabaseName("ix_energy_interval_readings");
        b.HasIndex(x => x.EndReadingId).HasDatabaseName("ix_energy_interval_end_reading_id");
        b.HasIndex(x => new { x.SourceId, x.StartAt }).HasDatabaseName("ix_energy_interval_source_id");
    }
}

internal sealed class AuditEventConfig : IEntityTypeConfiguration<AuditEvent>
{
    public void Configure(EntityTypeBuilder<AuditEvent> b)
    {
        b.ToTable("audit_event", t =>
        {
            t.HasCheckConstraint("ck_audit_event_actor", "actor_type IN ('ADMIN', 'SYSTEM', 'OPERATOR', 'ANONYMOUS')");
            t.HasCheckConstraint("ck_audit_event_outcome", "outcome IN ('SUCCESS', 'FAILURE', 'DENIED')");
        });
        b.HasKey(x => x.Id).HasName("pk_audit_event");
        b.Property(x => x.ActorId).HasMaxLength(100);
        b.Property(x => x.Action).HasMaxLength(100);
        b.Property(x => x.CorrelationId).HasMaxLength(64);
        b.HasIndex(x => x.OccurredAt).HasDatabaseName("ix_audit_event_occurred_at");
    }
}

internal sealed class WorkerHeartbeatConfig : IEntityTypeConfiguration<WorkerHeartbeat>
{
    public void Configure(EntityTypeBuilder<WorkerHeartbeat> b)
    {
        b.ToTable("worker_heartbeat", t =>
        {
            t.HasCheckConstraint("ck_worker_heartbeat_lag", "loop_lag_ms >= 0");
            t.HasCheckConstraint("ck_worker_heartbeat_status", "status IN ('RUNNING', 'DEGRADED', 'STOPPING')");
        });
        b.HasKey(x => x.WorkerId).HasName("pk_worker_heartbeat");
        b.Property(x => x.WorkerId).HasMaxLength(100);
        b.Property(x => x.SchemaVersion).HasMaxLength(32);
    }
}
