using System;
using Microsoft.EntityFrameworkCore.Migrations;
using NodaTime;

#nullable disable

namespace SCalenderPlus.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AddWebImports : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "web_import_sources",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    calendar_id = table.Column<Guid>(type: "uuid", nullable: false),
                    created_by = table.Column<Guid>(type: "uuid", nullable: false),
                    name = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: false),
                    url = table.Column<string>(type: "character varying(2000)", maxLength: 2000, nullable: false),
                    interval_hours = table.Column<int>(type: "integer", nullable: false),
                    time_zone = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    hints = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: true),
                    approval = table.Column<short>(type: "smallint", nullable: false),
                    paused_reason = table.Column<string>(type: "character varying(40)", maxLength: 40, nullable: true),
                    next_run_at = table.Column<Instant>(type: "timestamp with time zone", nullable: true),
                    schedule_id = table.Column<Guid>(type: "uuid", nullable: false),
                    last_content_hash = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: true),
                    http_etag = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: true),
                    http_last_modified = table.Column<Instant>(type: "timestamp with time zone", nullable: true),
                    consecutive_failures = table.Column<int>(type: "integer", nullable: false),
                    terms_accepted_at = table.Column<Instant>(type: "timestamp with time zone", nullable: false),
                    created_at = table.Column<Instant>(type: "timestamp with time zone", nullable: false),
                    updated_at = table.Column<Instant>(type: "timestamp with time zone", nullable: false),
                    xmin = table.Column<uint>(type: "xid", rowVersion: true, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_web_import_sources", x => x.id);
                    table.CheckConstraint("ck_web_import_sources_interval", "interval_hours >= 1");
                    table.ForeignKey(
                        name: "fk_web_import_sources_calendars_calendar_id",
                        column: x => x.calendar_id,
                        principalTable: "calendars",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "web_import_approvers",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    source_id = table.Column<Guid>(type: "uuid", nullable: false),
                    principal_type = table.Column<short>(type: "smallint", nullable: false),
                    principal_id = table.Column<Guid>(type: "uuid", nullable: false),
                    min_role = table.Column<short>(type: "smallint", nullable: true),
                    notify = table.Column<bool>(type: "boolean", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_web_import_approvers", x => x.id);
                    table.CheckConstraint("ck_web_import_approvers_principal", "(principal_type = 0 AND min_role IS NULL) OR (principal_type = 1 AND min_role IS NOT NULL)");
                    table.ForeignKey(
                        name: "fk_web_import_approvers_web_import_sources_source_id",
                        column: x => x.source_id,
                        principalTable: "web_import_sources",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "web_import_candidates",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    source_id = table.Column<Guid>(type: "uuid", nullable: false),
                    run_id = table.Column<Guid>(type: "uuid", nullable: false),
                    key = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false),
                    action = table.Column<short>(type: "smallint", nullable: false),
                    proposed = table.Column<string>(type: "jsonb", nullable: false),
                    original = table.Column<string>(type: "jsonb", nullable: false),
                    fields = table.Column<int>(type: "integer", nullable: false),
                    confidence = table.Column<double>(type: "double precision", nullable: false),
                    event_id = table.Column<Guid>(type: "uuid", nullable: true),
                    duplicate_of_event_id = table.Column<Guid>(type: "uuid", nullable: true),
                    state = table.Column<short>(type: "smallint", nullable: false),
                    reviewed_by = table.Column<Guid>(type: "uuid", nullable: true),
                    reviewed_at = table.Column<Instant>(type: "timestamp with time zone", nullable: true),
                    ends_at = table.Column<Instant>(type: "timestamp with time zone", nullable: false),
                    created_at = table.Column<Instant>(type: "timestamp with time zone", nullable: false),
                    updated_at = table.Column<Instant>(type: "timestamp with time zone", nullable: false),
                    xmin = table.Column<uint>(type: "xid", rowVersion: true, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_web_import_candidates", x => x.id);
                    table.ForeignKey(
                        name: "fk_web_import_candidates_web_import_sources_source_id",
                        column: x => x.source_id,
                        principalTable: "web_import_sources",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "web_import_items",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    source_id = table.Column<Guid>(type: "uuid", nullable: false),
                    key = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false),
                    event_id = table.Column<Guid>(type: "uuid", nullable: false),
                    applied = table.Column<string>(type: "jsonb", nullable: false),
                    missed_runs = table.Column<int>(type: "integer", nullable: false),
                    xmin = table.Column<uint>(type: "xid", rowVersion: true, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_web_import_items", x => x.id);
                    table.ForeignKey(
                        name: "fk_web_import_items_web_import_sources_source_id",
                        column: x => x.source_id,
                        principalTable: "web_import_sources",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "web_import_runs",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    source_id = table.Column<Guid>(type: "uuid", nullable: true),
                    billing_owner_id = table.Column<Guid>(type: "uuid", nullable: false),
                    started_at = table.Column<Instant>(type: "timestamp with time zone", nullable: false),
                    finished_at = table.Column<Instant>(type: "timestamp with time zone", nullable: false),
                    status = table.Column<short>(type: "smallint", nullable: false),
                    path = table.Column<short>(type: "smallint", nullable: false),
                    error = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: true),
                    found = table.Column<int>(type: "integer", nullable: false),
                    pending = table.Column<int>(type: "integer", nullable: false),
                    published = table.Column<int>(type: "integer", nullable: false),
                    skipped = table.Column<int>(type: "integer", nullable: false),
                    incomplete = table.Column<bool>(type: "boolean", nullable: false),
                    model = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: true),
                    prompt_version = table.Column<int>(type: "integer", nullable: true),
                    tokens_in = table.Column<long>(type: "bigint", nullable: false),
                    tokens_out = table.Column<long>(type: "bigint", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_web_import_runs", x => x.id);
                    table.ForeignKey(
                        name: "fk_web_import_runs_web_import_sources_source_id",
                        column: x => x.source_id,
                        principalTable: "web_import_sources",
                        principalColumn: "id",
                        onDelete: ReferentialAction.SetNull);
                });

            migrationBuilder.CreateIndex(
                name: "ix_web_import_approvers_principal_type_principal_id",
                table: "web_import_approvers",
                columns: new[] { "principal_type", "principal_id" });

            migrationBuilder.CreateIndex(
                name: "ix_web_import_approvers_source_id_principal_type_principal_id",
                table: "web_import_approvers",
                columns: new[] { "source_id", "principal_type", "principal_id" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ix_web_import_candidates_source_id_key",
                table: "web_import_candidates",
                columns: new[] { "source_id", "key" },
                unique: true,
                filter: "state = 0");

            migrationBuilder.CreateIndex(
                name: "ix_web_import_candidates_source_id_state_ends_at",
                table: "web_import_candidates",
                columns: new[] { "source_id", "state", "ends_at" });

            migrationBuilder.CreateIndex(
                name: "ix_web_import_items_source_id_key",
                table: "web_import_items",
                columns: new[] { "source_id", "key" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ix_web_import_runs_billing_owner_id_started_at",
                table: "web_import_runs",
                columns: new[] { "billing_owner_id", "started_at" });

            migrationBuilder.CreateIndex(
                name: "ix_web_import_runs_source_id_started_at",
                table: "web_import_runs",
                columns: new[] { "source_id", "started_at" });

            migrationBuilder.CreateIndex(
                name: "ix_web_import_sources_calendar_id",
                table: "web_import_sources",
                column: "calendar_id");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "web_import_approvers");

            migrationBuilder.DropTable(
                name: "web_import_candidates");

            migrationBuilder.DropTable(
                name: "web_import_items");

            migrationBuilder.DropTable(
                name: "web_import_runs");

            migrationBuilder.DropTable(
                name: "web_import_sources");
        }
    }
}
