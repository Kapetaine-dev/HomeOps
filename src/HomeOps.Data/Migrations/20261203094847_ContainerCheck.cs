using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace HomeOps.Data.Migrations
{
    /// <inheritdoc />
    public partial class ContainerCheck : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "container_check",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    container_id = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    requested_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    state = table.Column<string>(type: "text", nullable: false, defaultValue: "PENDING"),
                    connector_id = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: true),
                    result_code = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: true),
                    observed_state = table.Column<string>(type: "text", nullable: true),
                    observed_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_container_check", x => x.id);
                    table.CheckConstraint("ck_container_check_container_id", "container_id ~ '^[0-9a-f]{64}$'");
                    table.CheckConstraint("ck_container_check_observed", "(observed_state IS NULL) = (observed_at IS NULL)");
                    table.CheckConstraint("ck_container_check_observed_state", "observed_state IN ('created', 'running', 'paused', 'restarting', 'removing', 'exited', 'dead', 'unknown')");
                    table.CheckConstraint("ck_container_check_outcome", "CASE state WHEN 'PENDING' THEN connector_id IS NULL AND result_code IS NULL AND observed_state IS NULL WHEN 'DONE' THEN connector_id IS NOT NULL AND (result_code IS NULL) = (observed_state IS NOT NULL) ELSE result_code IS NOT NULL AND observed_state IS NULL END");
                    table.CheckConstraint("ck_container_check_state", "state IN ('PENDING', 'DONE', 'FAILED')");
                });

            migrationBuilder.CreateIndex(
                name: "ix_container_check_pending",
                table: "container_check",
                column: "requested_at",
                filter: "state = 'PENDING'");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "container_check");
        }
    }
}
