using System;
using Microsoft.EntityFrameworkCore.Migrations;

// Creates the audit schema and table mapped by AuditEventConfiguration.
// EF Core applies this only when an administrator runs database update.
#nullable disable

namespace StarDustTravelAgency.Api.Persistence.Migrations
{
    /// <summary>
    /// Adds the isolated AuditEvent storage to ApplicationDbContext's schema.
    /// Role grants and transactional enforcement belong to later slices.
    /// </summary>
    public partial class AddApplicationAudit : Migration
    {
        /// <summary>
        /// Creates AuditEvent's table without secondary indexes or relations.
        /// Matches AuditEventConfiguration; does not modify business tables.
        /// </summary>
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.EnsureSchema(
                name: "audit");

            migrationBuilder.CreateTable(
                name: "star_dust_events",
                schema: "audit",
                columns: table => new
                {
                    event_id = table.Column<Guid>(
                        type: "uuid",
                        nullable: false),
                    occurred_at_utc = table.Column<DateTimeOffset>(
                        type: "timestamp with time zone",
                        nullable: false),
                    user_subject = table.Column<string>(
                        type: "character varying(255)",
                        maxLength: 255,
                        nullable: false),
                    user_issuer = table.Column<string>(
                        type: "character varying(2048)",
                        maxLength: 2048,
                        nullable: false),
                    action = table.Column<string>(
                        type: "character varying(128)",
                        maxLength: 128,
                        nullable: false),
                    operation = table.Column<string>(
                        type: "character varying(16)",
                        maxLength: 16,
                        nullable: false),
                    resource_id = table.Column<string>(
                        type: "character varying(255)",
                        maxLength: 255,
                        nullable: true),
                    trace_id = table.Column<string>(
                        type: "character varying(64)",
                        maxLength: 64,
                        nullable: false),
                    details = table.Column<string>(
                        type: "text",
                        nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_star_dust_events", x => x.event_id);
                });
        }

        /// <summary>
        /// Drops AuditEvent storage and its records when reverting migration.
        /// Leaves the audit schema intact for other applications' tables.
        /// </summary>
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "star_dust_events",
                schema: "audit");
        }
    }
}
