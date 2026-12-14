using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Cotejo.Data.Migrations
{
    /// <inheritdoc />
    public partial class CreateOnboardingRequests : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "onboarding_requests",
                schema: "tenancy",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    caller_client_id = table.Column<string>(type: "character varying(255)", maxLength: 255, nullable: false),
                    idempotency_key = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    request_hash = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    tenant_id = table.Column<Guid>(type: "uuid", nullable: false),
                    status = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                    keycloak_user_id = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: true),
                    invite_sent_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    lease_until = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    completed_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    last_error_code = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_onboarding_requests", x => x.id);
                },
                comment: "Idempotency records of tenant onboarding (ADR-0014 section 5). Holds only the SHA-256 request hash, no personal data. Retention: keep rows at least 1 year, as long as the audit; purging is a follow-up.");

            migrationBuilder.CreateIndex(
                name: "ux_onboarding_requests_caller_key",
                schema: "tenancy",
                table: "onboarding_requests",
                columns: new[] { "caller_client_id", "idempotency_key" },
                unique: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "onboarding_requests",
                schema: "tenancy");
        }
    }
}
