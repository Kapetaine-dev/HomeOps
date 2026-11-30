using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace HomeOps.Data.Migrations
{
    /// <inheritdoc />
    public partial class AuditAnonymousActor : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropCheckConstraint(
                name: "ck_audit_event_actor",
                table: "audit_event");

            migrationBuilder.AddCheckConstraint(
                name: "ck_audit_event_actor",
                table: "audit_event",
                sql: "actor_type IN ('ADMIN', 'SYSTEM', 'OPERATOR', 'ANONYMOUS')");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropCheckConstraint(
                name: "ck_audit_event_actor",
                table: "audit_event");

            migrationBuilder.AddCheckConstraint(
                name: "ck_audit_event_actor",
                table: "audit_event",
                sql: "actor_type IN ('ADMIN', 'SYSTEM', 'OPERATOR')");
        }
    }
}
