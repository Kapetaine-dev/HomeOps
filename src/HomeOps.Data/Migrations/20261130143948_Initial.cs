using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace HomeOps.Data.Migrations
{
    /// <inheritdoc />
    public partial class Initial : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "admin_account",
                columns: table => new
                {
                    id = table.Column<short>(type: "smallint", nullable: false),
                    login = table.Column<string>(type: "character varying(80)", maxLength: 80, nullable: false),
                    normalized_login = table.Column<string>(type: "character varying(80)", maxLength: 80, nullable: false),
                    password_hash = table.Column<string>(type: "text", nullable: false),
                    failed_login_count = table.Column<int>(type: "integer", nullable: false, defaultValue: 0),
                    lockout_until = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    last_successful_login_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_admin_account", x => x.id);
                    table.CheckConstraint("ck_admin_account_failed_count", "failed_login_count >= 0");
                    table.CheckConstraint("ck_admin_account_singleton", "id = 1");
                });

            migrationBuilder.CreateTable(
                name: "audit_event",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    occurred_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    actor_type = table.Column<string>(type: "text", nullable: false),
                    actor_id = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: true),
                    action = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: false),
                    target_id = table.Column<Guid>(type: "uuid", nullable: true),
                    outcome = table.Column<string>(type: "text", nullable: false),
                    correlation_id = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_audit_event", x => x.id);
                    table.CheckConstraint("ck_audit_event_actor", "actor_type IN ('ADMIN', 'SYSTEM', 'OPERATOR')");
                    table.CheckConstraint("ck_audit_event_outcome", "outcome IN ('SUCCESS', 'FAILURE', 'DENIED')");
                });

            migrationBuilder.CreateTable(
                name: "energy_source",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    device_identity = table.Column<string>(type: "character varying(128)", maxLength: 128, nullable: false),
                    kind = table.Column<string>(type: "text", nullable: false),
                    enabled = table.Column<bool>(type: "boolean", nullable: false, defaultValue: false),
                    address = table.Column<string>(type: "character varying(253)", maxLength: 253, nullable: true),
                    credential_protected = table.Column<byte[]>(type: "bytea", nullable: true),
                    configured_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    tariff_eur_per_kwh = table.Column<decimal>(type: "numeric(6,4)", precision: 6, scale: 4, nullable: true),
                    max_power_w = table.Column<decimal>(type: "numeric(8,2)", precision: 8, scale: 2, nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_energy_source", x => x.id);
                    table.CheckConstraint("ck_energy_source_kind", "kind IN ('REAL', 'SIMULATED')");
                    table.CheckConstraint("ck_energy_source_max_power", "max_power_w > 0 AND max_power_w < 'Infinity'");
                    table.CheckConstraint("ck_energy_source_tariff", "tariff_eur_per_kwh BETWEEN 0 AND 10");
                });

            migrationBuilder.CreateTable(
                name: "instance_settings",
                columns: table => new
                {
                    id = table.Column<short>(type: "smallint", nullable: false),
                    initialized_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    timezone = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false, defaultValue: "Europe/Paris"),
                    notification_email = table.Column<string>(type: "character varying(254)", maxLength: 254, nullable: true),
                    theme_default = table.Column<string>(type: "text", nullable: false, defaultValue: "LIGHT"),
                    reduce_motion = table.Column<bool>(type: "boolean", nullable: false, defaultValue: false),
                    default_interval_seconds = table.Column<int>(type: "integer", nullable: false, defaultValue: 60),
                    default_timeout_seconds = table.Column<int>(type: "integer", nullable: false, defaultValue: 5),
                    default_fail_threshold = table.Column<short>(type: "smallint", nullable: false, defaultValue: (short)3),
                    default_success_threshold = table.Column<short>(type: "smallint", nullable: false, defaultValue: (short)2),
                    tls_warning_days = table.Column<short>(type: "smallint", nullable: false, defaultValue: (short)30),
                    xmin = table.Column<uint>(type: "xid", rowVersion: true, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_instance_settings", x => x.id);
                    table.CheckConstraint("ck_instance_settings_email", "notification_email !~ '[\\r\\n]'");
                    table.CheckConstraint("ck_instance_settings_interval", "default_interval_seconds BETWEEN 30 AND 3600");
                    table.CheckConstraint("ck_instance_settings_singleton", "id = 1");
                    table.CheckConstraint("ck_instance_settings_theme", "theme_default IN ('LIGHT', 'DARK', 'RED')");
                    table.CheckConstraint("ck_instance_settings_thresholds", "default_fail_threshold BETWEEN 1 AND 10 AND default_success_threshold BETWEEN 1 AND 10");
                    table.CheckConstraint("ck_instance_settings_timeout", "default_timeout_seconds BETWEEN 1 AND 15");
                    table.CheckConstraint("ck_instance_settings_tls_warning", "tls_warning_days BETWEEN 1 AND 90");
                });

            migrationBuilder.CreateTable(
                name: "service",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    name = table.Column<string>(type: "character varying(80)", maxLength: 80, nullable: false),
                    normalized_name = table.Column<string>(type: "character varying(80)", maxLength: 80, nullable: false),
                    address = table.Column<string>(type: "character varying(2048)", maxLength: 2048, nullable: false),
                    description = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: true),
                    troubleshooting_notes = table.Column<string>(type: "character varying(10000)", maxLength: 10000, nullable: true),
                    mode = table.Column<string>(type: "text", nullable: false, defaultValue: "NORMAL"),
                    mode_revision = table.Column<int>(type: "integer", nullable: false, defaultValue: 0),
                    xmin = table.Column<uint>(type: "xid", rowVersion: true, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_service", x => x.id);
                    table.CheckConstraint("ck_service_address", "address <> ''");
                    table.CheckConstraint("ck_service_mode", "mode IN ('NORMAL', 'MAINTENANCE', 'SUSPENDED')");
                    table.CheckConstraint("ck_service_name", "name <> ''");
                });

            migrationBuilder.CreateTable(
                name: "worker_heartbeat",
                columns: table => new
                {
                    worker_id = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: false),
                    last_seen_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    loop_lag_ms = table.Column<int>(type: "integer", nullable: false),
                    schema_version = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false),
                    status = table.Column<string>(type: "text", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_worker_heartbeat", x => x.worker_id);
                    table.CheckConstraint("ck_worker_heartbeat_lag", "loop_lag_ms >= 0");
                    table.CheckConstraint("ck_worker_heartbeat_status", "status IN ('RUNNING', 'DEGRADED', 'STOPPING')");
                });

            migrationBuilder.CreateTable(
                name: "auth_session",
                columns: table => new
                {
                    id_hash = table.Column<byte[]>(type: "bytea", nullable: false),
                    principal_type = table.Column<string>(type: "text", nullable: false),
                    admin_account_id = table.Column<short>(type: "smallint", nullable: true),
                    credential_version = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: true),
                    created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    last_seen_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    expires_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    absolute_expires_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    revoked_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_auth_session", x => x.id_hash);
                    table.CheckConstraint("ck_auth_session_admin", "(principal_type = 'ADMIN') = (admin_account_id IS NOT NULL)");
                    table.CheckConstraint("ck_auth_session_expiry", "expires_at <= absolute_expires_at");
                    table.CheckConstraint("ck_auth_session_kiosk", "(principal_type = 'KIOSK') = (credential_version IS NOT NULL)");
                    table.CheckConstraint("ck_auth_session_principal", "principal_type IN ('ADMIN', 'KIOSK')");
                    table.ForeignKey(
                        name: "fk_auth_session_admin_account",
                        column: x => x.admin_account_id,
                        principalTable: "admin_account",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "energy_epoch",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    source_id = table.Column<Guid>(type: "uuid", nullable: false),
                    started_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    ended_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    reason = table.Column<string>(type: "text", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_energy_epoch", x => x.id);
                    table.UniqueConstraint("ak_energy_epoch_source", x => new { x.id, x.source_id });
                    table.CheckConstraint("ck_energy_epoch_dates", "ended_at IS NULL OR ended_at >= started_at");
                    table.CheckConstraint("ck_energy_epoch_reason", "reason IN ('FIRST_REFERENCE', 'COUNTER_RESET', 'IDENTITY_CHANGED')");
                    table.ForeignKey(
                        name: "fk_energy_epoch_source",
                        column: x => x.source_id,
                        principalTable: "energy_source",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "docker_association",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    service_id = table.Column<Guid>(type: "uuid", nullable: false),
                    connector_id = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: false),
                    container_id = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    revision = table.Column<int>(type: "integer", nullable: false, defaultValue: 1),
                    active_from = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    inactive_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    last_state = table.Column<string>(type: "text", nullable: true),
                    last_observed_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_docker_association", x => x.id);
                    table.UniqueConstraint("ak_docker_association_container", x => new { x.id, x.connector_id, x.container_id });
                    table.CheckConstraint("ck_docker_association_container_id", "container_id ~ '^[0-9a-f]{64}$'");
                    table.CheckConstraint("ck_docker_association_last_state", "last_state IN ('created', 'running', 'paused', 'restarting', 'removing', 'exited', 'dead', 'unknown')");
                    table.CheckConstraint("ck_docker_association_validity", "inactive_at IS NULL OR inactive_at >= active_from");
                    table.ForeignKey(
                        name: "fk_docker_association_service",
                        column: x => x.service_id,
                        principalTable: "service",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "maintenance",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    service_id = table.Column<Guid>(type: "uuid", nullable: false),
                    started_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    ends_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    ended_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    reason = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_maintenance", x => x.id);
                    table.CheckConstraint("ck_maintenance_duration", "ends_at - started_at BETWEEN interval '5 minutes' AND interval '7 days'");
                    table.CheckConstraint("ck_maintenance_ended", "ended_at IS NULL OR ended_at >= started_at");
                    table.ForeignKey(
                        name: "fk_maintenance_service",
                        column: x => x.service_id,
                        principalTable: "service",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "probe",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    service_id = table.Column<Guid>(type: "uuid", nullable: false),
                    name = table.Column<string>(type: "character varying(80)", maxLength: 80, nullable: false),
                    type = table.Column<string>(type: "text", nullable: false),
                    target = table.Column<string>(type: "character varying(2048)", maxLength: 2048, nullable: false),
                    port = table.Column<int>(type: "integer", nullable: true),
                    sni = table.Column<string>(type: "character varying(253)", maxLength: 253, nullable: true),
                    interval_seconds = table.Column<int>(type: "integer", nullable: false),
                    timeout_seconds = table.Column<int>(type: "integer", nullable: false),
                    expected_status = table.Column<short>(type: "smallint", nullable: true),
                    fail_threshold = table.Column<short>(type: "smallint", nullable: false),
                    success_threshold = table.Column<short>(type: "smallint", nullable: false),
                    revision = table.Column<int>(type: "integer", nullable: false, defaultValue: 1),
                    retired_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    next_due_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_probe", x => x.id);
                    table.CheckConstraint("ck_probe_expected_status", "(type = 'HTTP') = (expected_status IS NOT NULL) AND (expected_status IS NULL OR expected_status BETWEEN 100 AND 599)");
                    table.CheckConstraint("ck_probe_interval", "CASE type WHEN 'TLS' THEN interval_seconds BETWEEN 3600 AND 86400 ELSE interval_seconds BETWEEN 30 AND 3600 END");
                    table.CheckConstraint("ck_probe_name", "name <> ''");
                    table.CheckConstraint("ck_probe_port", "(type = 'HTTP') = (port IS NULL) AND (port IS NULL OR port BETWEEN 1 AND 65535)");
                    table.CheckConstraint("ck_probe_sni", "sni IS NULL OR type = 'TLS'");
                    table.CheckConstraint("ck_probe_target", "target <> ''");
                    table.CheckConstraint("ck_probe_thresholds", "fail_threshold BETWEEN 1 AND 10 AND success_threshold BETWEEN 1 AND 10");
                    table.CheckConstraint("ck_probe_timeout", "timeout_seconds BETWEEN 1 AND 15 AND interval_seconds > timeout_seconds");
                    table.CheckConstraint("ck_probe_type", "type IN ('HTTP', 'TCP', 'TLS')");
                    table.ForeignKey(
                        name: "fk_probe_service",
                        column: x => x.service_id,
                        principalTable: "service",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "energy_reading",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    source_id = table.Column<Guid>(type: "uuid", nullable: false),
                    epoch_id = table.Column<Guid>(type: "uuid", nullable: true),
                    observed_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    power_w = table.Column<decimal>(type: "numeric(10,3)", precision: 10, scale: 3, nullable: true),
                    total_wh = table.Column<decimal>(type: "numeric(14,3)", precision: 14, scale: 3, nullable: true),
                    quality = table.Column<string>(type: "text", nullable: false),
                    error_code = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_energy_reading", x => x.id);
                    table.CheckConstraint("ck_energy_reading_quality", "quality IN ('VALID', 'INVALID', 'ERROR')");
                    table.CheckConstraint("ck_energy_reading_valid", "quality <> 'VALID' OR (epoch_id IS NOT NULL AND power_w IS NOT NULL AND total_wh IS NOT NULL)");
                    table.CheckConstraint("ck_energy_reading_values", "power_w >= 0 AND power_w < 'Infinity' AND total_wh >= 0 AND total_wh < 'Infinity'");
                    table.ForeignKey(
                        name: "fk_energy_reading_epoch",
                        columns: x => new { x.epoch_id, x.source_id },
                        principalTable: "energy_epoch",
                        principalColumns: new[] { "id", "source_id" },
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "fk_energy_reading_source",
                        column: x => x.source_id,
                        principalTable: "energy_source",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "intervention",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    association_id = table.Column<Guid>(type: "uuid", nullable: false),
                    connector_id = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: false),
                    container_id = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    idempotency_key = table.Column<Guid>(type: "uuid", nullable: false),
                    request_hash = table.Column<byte[]>(type: "bytea", nullable: false),
                    action = table.Column<string>(type: "text", nullable: false),
                    protection_snapshot = table.Column<string>(type: "text", nullable: true),
                    state = table.Column<string>(type: "text", nullable: false, defaultValue: "QUEUED"),
                    requested_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    dispatched_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    completed_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    result_code = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: true),
                    lock_released_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    lock_release_reason = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: true),
                    verified_by = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_intervention", x => x.id);
                    table.CheckConstraint("ck_intervention_action", "action IN ('START', 'STOP', 'RESTART')");
                    table.CheckConstraint("ck_intervention_completed", "(state IN ('SUCCEEDED', 'FAILED')) = (completed_at IS NOT NULL)");
                    table.CheckConstraint("ck_intervention_lock_release", "(lock_released_at IS NULL) = (lock_release_reason IS NULL) AND (lock_released_at IS NULL OR (state = 'UNKNOWN' AND verified_by IS NOT NULL))");
                    table.CheckConstraint("ck_intervention_protection", "CASE WHEN protection_snapshot IS NULL THEN action <> 'STOP' ELSE protection_snapshot IN ('MAINTENANCE', 'SUSPENDED') END");
                    table.CheckConstraint("ck_intervention_state", "state IN ('QUEUED', 'RUNNING', 'SUCCEEDED', 'FAILED', 'UNKNOWN')");
                    table.ForeignKey(
                        name: "fk_intervention_association",
                        columns: x => new { x.association_id, x.connector_id, x.container_id },
                        principalTable: "docker_association",
                        principalColumns: new[] { "id", "connector_id", "container_id" },
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "incident",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    probe_id = table.Column<Guid>(type: "uuid", nullable: false),
                    probe_revision = table.Column<int>(type: "integer", nullable: false),
                    target_snapshot = table.Column<string>(type: "character varying(2048)", maxLength: 2048, nullable: false),
                    type_snapshot = table.Column<string>(type: "text", nullable: false),
                    status = table.Column<string>(type: "text", nullable: false),
                    first_failure_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    opened_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    acknowledged_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    resolved_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    closed_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    closure_reason = table.Column<string>(type: "text", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_incident", x => x.id);
                    table.CheckConstraint("ck_incident_acknowledged", "status <> 'ACKNOWLEDGED' OR acknowledged_at IS NOT NULL");
                    table.CheckConstraint("ck_incident_active", "status NOT IN ('OPEN', 'ACKNOWLEDGED') OR (resolved_at IS NULL AND closed_at IS NULL)");
                    table.CheckConstraint("ck_incident_closed", "(status = 'CLOSED') = (closed_at IS NOT NULL) AND (status = 'CLOSED') = (closure_reason IS NOT NULL)");
                    table.CheckConstraint("ck_incident_closure_reason", "closure_reason IN ('CONFIGURATION_REPLACED')");
                    table.CheckConstraint("ck_incident_dates", "first_failure_at <= opened_at AND (acknowledged_at IS NULL OR acknowledged_at >= opened_at) AND (resolved_at IS NULL OR resolved_at >= opened_at) AND (closed_at IS NULL OR closed_at >= opened_at)");
                    table.CheckConstraint("ck_incident_open", "status <> 'OPEN' OR acknowledged_at IS NULL");
                    table.CheckConstraint("ck_incident_resolved", "(status = 'RESOLVED') = (resolved_at IS NOT NULL)");
                    table.CheckConstraint("ck_incident_status", "status IN ('OPEN', 'ACKNOWLEDGED', 'RESOLVED', 'CLOSED')");
                    table.CheckConstraint("ck_incident_type_snapshot", "type_snapshot IN ('HTTP', 'TCP', 'TLS')");
                    table.ForeignKey(
                        name: "fk_incident_probe",
                        column: x => x.probe_id,
                        principalTable: "probe",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "probe_result",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    execution_id = table.Column<Guid>(type: "uuid", nullable: false),
                    probe_id = table.Column<Guid>(type: "uuid", nullable: false),
                    probe_revision = table.Column<int>(type: "integer", nullable: false),
                    mode_revision = table.Column<int>(type: "integer", nullable: false),
                    started_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    observed_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    duration_ms = table.Column<int>(type: "integer", nullable: false),
                    outcome = table.Column<string>(type: "text", nullable: false),
                    error_code = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: true),
                    http_status = table.Column<short>(type: "smallint", nullable: true),
                    tls_not_after = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    fingerprint = table.Column<string>(type: "character varying(128)", maxLength: 128, nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_probe_result", x => x.id);
                    table.CheckConstraint("ck_probe_result_duration", "duration_ms >= 0 AND observed_at >= started_at");
                    table.CheckConstraint("ck_probe_result_http_status", "http_status BETWEEN 100 AND 599");
                    table.CheckConstraint("ck_probe_result_outcome", "outcome IN ('PASS', 'FAIL', 'ERROR_INTERNAL')");
                    table.ForeignKey(
                        name: "fk_probe_result_probe",
                        column: x => x.probe_id,
                        principalTable: "probe",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "energy_interval",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    source_id = table.Column<Guid>(type: "uuid", nullable: false),
                    epoch_id = table.Column<Guid>(type: "uuid", nullable: false),
                    start_reading_id = table.Column<Guid>(type: "uuid", nullable: false),
                    end_reading_id = table.Column<Guid>(type: "uuid", nullable: false),
                    start_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    end_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    delta_wh = table.Column<decimal>(type: "numeric(14,3)", precision: 14, scale: 3, nullable: false),
                    quality = table.Column<string>(type: "text", nullable: false),
                    is_continuous = table.Column<bool>(type: "boolean", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_energy_interval", x => x.id);
                    table.CheckConstraint("ck_energy_interval_bounds", "start_reading_id <> end_reading_id AND end_at > start_at");
                    table.CheckConstraint("ck_energy_interval_delta", "delta_wh >= 0 AND delta_wh < 'Infinity'");
                    table.CheckConstraint("ck_energy_interval_quality", "quality IN ('VALID', 'IMPLAUSIBLE')");
                    table.ForeignKey(
                        name: "fk_energy_interval_end",
                        column: x => x.end_reading_id,
                        principalTable: "energy_reading",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "fk_energy_interval_epoch",
                        columns: x => new { x.epoch_id, x.source_id },
                        principalTable: "energy_epoch",
                        principalColumns: new[] { "id", "source_id" },
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "fk_energy_interval_start",
                        column: x => x.start_reading_id,
                        principalTable: "energy_reading",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "incident_note",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    incident_id = table.Column<Guid>(type: "uuid", nullable: false),
                    created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    text = table.Column<string>(type: "character varying(4000)", maxLength: 4000, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_incident_note", x => x.id);
                    table.CheckConstraint("ck_incident_note_text", "text <> ''");
                    table.ForeignKey(
                        name: "fk_incident_note_incident",
                        column: x => x.incident_id,
                        principalTable: "incident",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "notification_outbox",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    event_key = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false),
                    recipient = table.Column<string>(type: "character varying(254)", maxLength: 254, nullable: false),
                    type = table.Column<string>(type: "text", nullable: false),
                    probe_id = table.Column<Guid>(type: "uuid", nullable: true),
                    incident_id = table.Column<Guid>(type: "uuid", nullable: true),
                    state = table.Column<string>(type: "text", nullable: false, defaultValue: "PENDING"),
                    attempts = table.Column<short>(type: "smallint", nullable: false, defaultValue: (short)0),
                    next_attempt_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    message_id = table.Column<string>(type: "character varying(255)", maxLength: 255, nullable: true),
                    last_error = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: true),
                    created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_notification_outbox", x => x.id);
                    table.CheckConstraint("ck_notification_outbox_attempts", "attempts BETWEEN 0 AND 3");
                    table.CheckConstraint("ck_notification_outbox_pending", "state <> 'PENDING' OR next_attempt_at IS NOT NULL");
                    table.CheckConstraint("ck_notification_outbox_recipient", "recipient !~ '[\\r\\n]'");
                    table.CheckConstraint("ck_notification_outbox_state", "state IN ('PENDING', 'SENT', 'FAILED', 'UNKNOWN', 'CANCELED')");
                    table.CheckConstraint("ck_notification_outbox_target", "CASE type WHEN 'TEST' THEN probe_id IS NULL AND incident_id IS NULL WHEN 'TLS_WARNING' THEN probe_id IS NOT NULL AND incident_id IS NULL ELSE probe_id IS NULL AND incident_id IS NOT NULL END");
                    table.CheckConstraint("ck_notification_outbox_type", "type IN ('INCIDENT_OPENED', 'INCIDENT_RESOLVED', 'TLS_WARNING', 'TEST')");
                    table.ForeignKey(
                        name: "fk_notification_outbox_incident",
                        column: x => x.incident_id,
                        principalTable: "incident",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                    table.ForeignKey(
                        name: "fk_notification_outbox_probe",
                        column: x => x.probe_id,
                        principalTable: "probe",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "check_request",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    probe_id = table.Column<Guid>(type: "uuid", nullable: false),
                    idempotency_key = table.Column<Guid>(type: "uuid", nullable: false),
                    requested_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    state = table.Column<string>(type: "text", nullable: false, defaultValue: "PENDING"),
                    result_id = table.Column<Guid>(type: "uuid", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_check_request", x => x.id);
                    table.CheckConstraint("ck_check_request_state", "state IN ('PENDING', 'RUNNING', 'DONE', 'FAILED')");
                    table.ForeignKey(
                        name: "fk_check_request_probe",
                        column: x => x.probe_id,
                        principalTable: "probe",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                    table.ForeignKey(
                        name: "fk_check_request_result",
                        column: x => x.result_id,
                        principalTable: "probe_result",
                        principalColumn: "id",
                        onDelete: ReferentialAction.SetNull);
                });

            migrationBuilder.CreateTable(
                name: "probe_state",
                columns: table => new
                {
                    probe_id = table.Column<Guid>(type: "uuid", nullable: false),
                    fail_streak = table.Column<int>(type: "integer", nullable: false, defaultValue: 0),
                    success_streak = table.Column<int>(type: "integer", nullable: false, defaultValue: 0),
                    first_failure_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    last_applied_result_id = table.Column<Guid>(type: "uuid", nullable: true),
                    health_state = table.Column<string>(type: "text", nullable: false, defaultValue: "UNKNOWN"),
                    tls_episode_fingerprint = table.Column<string>(type: "character varying(128)", maxLength: 128, nullable: true),
                    tls_episode_started_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    tls_notified_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_probe_state", x => x.probe_id);
                    table.CheckConstraint("ck_probe_state_health", "health_state IN ('UNKNOWN', 'UP', 'DOWN')");
                    table.CheckConstraint("ck_probe_state_streaks", "fail_streak >= 0 AND success_streak >= 0");
                    table.CheckConstraint("ck_probe_state_tls_episode", "(tls_episode_fingerprint IS NULL) = (tls_episode_started_at IS NULL)");
                    table.ForeignKey(
                        name: "fk_probe_state_last_result",
                        column: x => x.last_applied_result_id,
                        principalTable: "probe_result",
                        principalColumn: "id",
                        onDelete: ReferentialAction.SetNull);
                    table.ForeignKey(
                        name: "fk_probe_state_probe",
                        column: x => x.probe_id,
                        principalTable: "probe",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateIndex(
                name: "ix_audit_event_occurred_at",
                table: "audit_event",
                column: "occurred_at");

            migrationBuilder.CreateIndex(
                name: "ix_auth_session_absolute_expires_at",
                table: "auth_session",
                column: "absolute_expires_at");

            migrationBuilder.CreateIndex(
                name: "ix_check_request_active",
                table: "check_request",
                column: "probe_id",
                unique: true,
                filter: "state IN ('PENDING', 'RUNNING')");

            migrationBuilder.CreateIndex(
                name: "ix_check_request_idempotency_key",
                table: "check_request",
                column: "idempotency_key",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ix_check_request_result_id",
                table: "check_request",
                column: "result_id",
                filter: "result_id IS NOT NULL");

            migrationBuilder.CreateIndex(
                name: "ix_docker_association_container_active",
                table: "docker_association",
                columns: new[] { "connector_id", "container_id" },
                unique: true,
                filter: "inactive_at IS NULL");

            migrationBuilder.CreateIndex(
                name: "ix_docker_association_service_active",
                table: "docker_association",
                column: "service_id",
                unique: true,
                filter: "inactive_at IS NULL");

            migrationBuilder.CreateIndex(
                name: "ix_energy_epoch_current",
                table: "energy_epoch",
                column: "source_id",
                unique: true,
                filter: "ended_at IS NULL");

            migrationBuilder.CreateIndex(
                name: "ix_energy_interval_end_reading_id",
                table: "energy_interval",
                column: "end_reading_id");

            migrationBuilder.CreateIndex(
                name: "ix_energy_interval_readings",
                table: "energy_interval",
                columns: new[] { "start_reading_id", "end_reading_id" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ix_energy_interval_source_id",
                table: "energy_interval",
                columns: new[] { "source_id", "start_at" });

            migrationBuilder.CreateIndex(
                name: "ix_energy_reading_epoch_id",
                table: "energy_reading",
                column: "epoch_id",
                filter: "epoch_id IS NOT NULL");

            migrationBuilder.CreateIndex(
                name: "ix_energy_reading_source_id_observed_at",
                table: "energy_reading",
                columns: new[] { "source_id", "observed_at" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ix_energy_source_enabled",
                table: "energy_source",
                column: "enabled",
                unique: true,
                filter: "enabled");

            migrationBuilder.CreateIndex(
                name: "ix_incident_active",
                table: "incident",
                column: "probe_id",
                unique: true,
                filter: "status IN ('OPEN', 'ACKNOWLEDGED')");

            migrationBuilder.CreateIndex(
                name: "ix_incident_probe_id",
                table: "incident",
                columns: new[] { "probe_id", "opened_at" },
                descending: new[] { false, true });

            migrationBuilder.CreateIndex(
                name: "ix_incident_note_incident_id",
                table: "incident_note",
                columns: new[] { "incident_id", "created_at" });

            migrationBuilder.CreateIndex(
                name: "ix_intervention_association_id",
                table: "intervention",
                columns: new[] { "association_id", "requested_at" },
                descending: new[] { false, true });

            migrationBuilder.CreateIndex(
                name: "ix_intervention_blocking",
                table: "intervention",
                columns: new[] { "connector_id", "container_id" },
                unique: true,
                filter: "state IN ('QUEUED', 'RUNNING') OR (state = 'UNKNOWN' AND lock_released_at IS NULL)");

            migrationBuilder.CreateIndex(
                name: "ix_intervention_idempotency_key",
                table: "intervention",
                column: "idempotency_key",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ix_intervention_queued",
                table: "intervention",
                column: "requested_at",
                filter: "state = 'QUEUED'");

            migrationBuilder.CreateIndex(
                name: "ix_maintenance_active",
                table: "maintenance",
                column: "service_id",
                unique: true,
                filter: "ended_at IS NULL");

            migrationBuilder.CreateIndex(
                name: "ix_maintenance_service_id",
                table: "maintenance",
                columns: new[] { "service_id", "started_at" },
                descending: new[] { false, true });

            migrationBuilder.CreateIndex(
                name: "ix_notification_outbox_dispatch",
                table: "notification_outbox",
                columns: new[] { "state", "next_attempt_at" });

            migrationBuilder.CreateIndex(
                name: "ix_notification_outbox_event_key_recipient",
                table: "notification_outbox",
                columns: new[] { "event_key", "recipient" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ix_notification_outbox_incident_id",
                table: "notification_outbox",
                column: "incident_id",
                filter: "incident_id IS NOT NULL");

            migrationBuilder.CreateIndex(
                name: "ix_notification_outbox_probe_id",
                table: "notification_outbox",
                column: "probe_id",
                filter: "probe_id IS NOT NULL");

            migrationBuilder.CreateIndex(
                name: "ix_probe_next_due_at",
                table: "probe",
                column: "next_due_at",
                filter: "retired_at IS NULL");

            migrationBuilder.CreateIndex(
                name: "ix_probe_service_id",
                table: "probe",
                column: "service_id");

            migrationBuilder.CreateIndex(
                name: "ix_probe_result_execution_id",
                table: "probe_result",
                column: "execution_id",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ix_probe_result_probe_id_observed_at",
                table: "probe_result",
                columns: new[] { "probe_id", "observed_at" },
                descending: new[] { false, true });

            migrationBuilder.CreateIndex(
                name: "ix_probe_state_last_applied_result_id",
                table: "probe_state",
                column: "last_applied_result_id",
                filter: "last_applied_result_id IS NOT NULL");

            migrationBuilder.CreateIndex(
                name: "ix_service_normalized_name",
                table: "service",
                column: "normalized_name",
                unique: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "audit_event");

            migrationBuilder.DropTable(
                name: "auth_session");

            migrationBuilder.DropTable(
                name: "check_request");

            migrationBuilder.DropTable(
                name: "energy_interval");

            migrationBuilder.DropTable(
                name: "incident_note");

            migrationBuilder.DropTable(
                name: "instance_settings");

            migrationBuilder.DropTable(
                name: "intervention");

            migrationBuilder.DropTable(
                name: "maintenance");

            migrationBuilder.DropTable(
                name: "notification_outbox");

            migrationBuilder.DropTable(
                name: "probe_state");

            migrationBuilder.DropTable(
                name: "worker_heartbeat");

            migrationBuilder.DropTable(
                name: "admin_account");

            migrationBuilder.DropTable(
                name: "energy_reading");

            migrationBuilder.DropTable(
                name: "docker_association");

            migrationBuilder.DropTable(
                name: "incident");

            migrationBuilder.DropTable(
                name: "probe_result");

            migrationBuilder.DropTable(
                name: "energy_epoch");

            migrationBuilder.DropTable(
                name: "probe");

            migrationBuilder.DropTable(
                name: "energy_source");

            migrationBuilder.DropTable(
                name: "service");
        }
    }
}
