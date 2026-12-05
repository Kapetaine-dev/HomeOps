using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace HomeOps.Data.Migrations
{
    /// <inheritdoc />
    public partial class EnergyCheck : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropCheckConstraint(
                name: "ck_energy_epoch_reason",
                table: "energy_epoch");

            migrationBuilder.CreateTable(
                name: "energy_check",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    address = table.Column<string>(type: "character varying(253)", maxLength: 253, nullable: false),
                    credential_protected = table.Column<byte[]>(type: "bytea", nullable: true),
                    requested_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    state = table.Column<string>(type: "text", nullable: false, defaultValue: "PENDING"),
                    result_code = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: true),
                    device_identity = table.Column<string>(type: "character varying(128)", maxLength: 128, nullable: true),
                    power_w = table.Column<decimal>(type: "numeric(10,3)", precision: 10, scale: 3, nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_energy_check", x => x.id);
                    table.CheckConstraint("ck_energy_check_outcome", "CASE state WHEN 'PENDING' THEN result_code IS NULL AND device_identity IS NULL AND power_w IS NULL WHEN 'DONE' THEN credential_protected IS NULL AND result_code IS NULL AND device_identity IS NOT NULL AND power_w IS NOT NULL ELSE credential_protected IS NULL AND result_code IS NOT NULL AND device_identity IS NULL AND power_w IS NULL END");
                    table.CheckConstraint("ck_energy_check_power", "power_w >= 0 AND power_w < 'Infinity'");
                    table.CheckConstraint("ck_energy_check_state", "state IN ('PENDING', 'DONE', 'FAILED')");
                });

            migrationBuilder.AddCheckConstraint(
                name: "ck_energy_epoch_reason",
                table: "energy_epoch",
                sql: "reason IN ('FIRST_REFERENCE', 'COUNTER_RESET')");

            migrationBuilder.AddCheckConstraint(
                name: "ck_energy_source_enabled",
                table: "energy_source",
                sql: "NOT enabled OR (address IS NOT NULL AND max_power_w IS NOT NULL)");

            migrationBuilder.CreateIndex(
                name: "ix_energy_check_pending",
                table: "energy_check",
                column: "requested_at",
                filter: "state = 'PENDING'");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "energy_check");

            migrationBuilder.DropCheckConstraint(
                name: "ck_energy_source_enabled",
                table: "energy_source");

            migrationBuilder.DropCheckConstraint(
                name: "ck_energy_epoch_reason",
                table: "energy_epoch");

            migrationBuilder.AddCheckConstraint(
                name: "ck_energy_epoch_reason",
                table: "energy_epoch",
                sql: "reason IN ('FIRST_REFERENCE', 'COUNTER_RESET', 'IDENTITY_CHANGED')");
        }
    }
}
