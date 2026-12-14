using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Cotejo.Data.Migrations
{
    /// <inheritdoc />
    public partial class CreateAuditEntries : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.EnsureSchema(
                name: "audit");

            migrationBuilder.CreateTable(
                name: "audit_entries",
                schema: "audit",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    tenant_id = table.Column<Guid>(type: "uuid", nullable: false),
                    operation_id = table.Column<Guid>(type: "uuid", nullable: false),
                    category = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false),
                    phase = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false),
                    action = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false),
                    client_id = table.Column<string>(type: "character varying(255)", maxLength: 255, nullable: true),
                    actor_principal_type = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: false),
                    actor_subject = table.Column<string>(type: "character varying(255)", maxLength: 255, nullable: false, comment: "Personal data (the actor's sub)."),
                    actor_client_id = table.Column<string>(type: "character varying(255)", maxLength: 255, nullable: true),
                    outcome = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: true),
                    error_code = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: true),
                    occurred_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    trace_id = table.Column<string>(type: "character varying(32)", maxLength: 32, nullable: true),
                    recorded_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_audit_entries", x => x.id);
                },
                comment: "Immutable audit trail of Tenancy operations (ADR-0013 section 7, ADR-0014 section 8). Append-only; entries are kept at least 1 year (a trigger rejects any update and any delete of a younger row). Cotejo operators only: no tenant has access. actor_subject is personal data.");

            migrationBuilder.CreateIndex(
                name: "ix_audit_entries_operation_id",
                schema: "audit",
                table: "audit_entries",
                column: "operation_id");

            // ADR-0013 resolved questions: the trail is append-only and entries are kept at least one year.
            // No update is ever allowed; a delete is allowed only for a row older than one year (the future
            // retention job); truncate never. The database enforces it, whatever code runs.
            migrationBuilder.Sql(
                """
                CREATE FUNCTION audit.audit_entries_guard() RETURNS trigger
                LANGUAGE plpgsql AS $$
                BEGIN
                    IF TG_OP = 'DELETE' THEN
                        IF OLD.recorded_at <= now() - interval '1 year' THEN
                            RETURN OLD;
                        END IF;
                    END IF;
                    RAISE EXCEPTION 'audit.audit_entries is append-only and keeps entries at least one year (% refused)', TG_OP
                        USING ERRCODE = 'restrict_violation';
                END;
                $$;
                """);

            migrationBuilder.Sql(
                """
                CREATE TRIGGER trg_audit_entries_guard
                BEFORE UPDATE OR DELETE ON audit.audit_entries
                FOR EACH ROW EXECUTE FUNCTION audit.audit_entries_guard();
                """);

            migrationBuilder.Sql(
                """
                CREATE TRIGGER trg_audit_entries_no_truncate
                BEFORE TRUNCATE ON audit.audit_entries
                FOR EACH STATEMENT EXECUTE FUNCTION audit.audit_entries_guard();
                """);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql("DROP TRIGGER trg_audit_entries_no_truncate ON audit.audit_entries;");
            migrationBuilder.Sql("DROP TRIGGER trg_audit_entries_guard ON audit.audit_entries;");
            migrationBuilder.Sql("DROP FUNCTION audit.audit_entries_guard();");

            migrationBuilder.DropTable(
                name: "audit_entries",
                schema: "audit");
        }
    }
}
