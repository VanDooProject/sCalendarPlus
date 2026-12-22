using System;
using Microsoft.EntityFrameworkCore.Migrations;
using NodaTime;

#nullable disable

namespace SCalenderPlus.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AddIcsSubscriptions : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<Guid>(
                name: "ics_subscription_id",
                table: "events",
                type: "uuid",
                nullable: true);

            migrationBuilder.AddColumn<Instant>(
                name: "locally_modified_at",
                table: "events",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "missed_syncs",
                table: "events",
                type: "integer",
                nullable: false,
                defaultValue: 0);

            migrationBuilder.CreateTable(
                name: "ics_subscriptions",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    calendar_id = table.Column<Guid>(type: "uuid", nullable: false),
                    created_by = table.Column<Guid>(type: "uuid", nullable: false),
                    name = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: false),
                    url = table.Column<string>(type: "character varying(2000)", maxLength: 2000, nullable: false),
                    interval_minutes = table.Column<int>(type: "integer", nullable: false),
                    enabled = table.Column<bool>(type: "boolean", nullable: false),
                    next_run_at = table.Column<Instant>(type: "timestamp with time zone", nullable: false),
                    last_run_at = table.Column<Instant>(type: "timestamp with time zone", nullable: true),
                    last_success_at = table.Column<Instant>(type: "timestamp with time zone", nullable: true),
                    last_error = table.Column<string>(type: "character varying(50)", maxLength: 50, nullable: true),
                    consecutive_failures = table.Column<int>(type: "integer", nullable: false),
                    http_etag = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: true),
                    http_last_modified = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: true),
                    content_hash = table.Column<byte[]>(type: "bytea", nullable: true),
                    has_missing_events = table.Column<bool>(type: "boolean", nullable: false),
                    created_at = table.Column<Instant>(type: "timestamp with time zone", nullable: false),
                    updated_at = table.Column<Instant>(type: "timestamp with time zone", nullable: false),
                    xmin = table.Column<uint>(type: "xid", rowVersion: true, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_ics_subscriptions", x => x.id);
                    table.CheckConstraint("ck_ics_subscriptions_interval_minutes", "interval_minutes BETWEEN 1 AND 10080");
                    table.ForeignKey(
                        name: "fk_ics_subscriptions_calendars_calendar_id",
                        column: x => x.calendar_id,
                        principalTable: "calendars",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateIndex(
                name: "ix_events_ics_subscription_id_uid",
                table: "events",
                columns: new[] { "ics_subscription_id", "uid" },
                unique: true,
                filter: "ics_subscription_id IS NOT NULL");

            migrationBuilder.CreateIndex(
                name: "ix_ics_subscriptions_calendar_id",
                table: "ics_subscriptions",
                column: "calendar_id");

            migrationBuilder.CreateIndex(
                name: "ix_ics_subscriptions_next_run_at",
                table: "ics_subscriptions",
                column: "next_run_at",
                filter: "enabled");

            migrationBuilder.AddForeignKey(
                name: "fk_events_ics_subscriptions_ics_subscription_id",
                table: "events",
                column: "ics_subscription_id",
                principalTable: "ics_subscriptions",
                principalColumn: "id",
                onDelete: ReferentialAction.SetNull);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropForeignKey(
                name: "fk_events_ics_subscriptions_ics_subscription_id",
                table: "events");

            migrationBuilder.DropTable(
                name: "ics_subscriptions");

            migrationBuilder.DropIndex(
                name: "ix_events_ics_subscription_id_uid",
                table: "events");

            migrationBuilder.DropColumn(
                name: "ics_subscription_id",
                table: "events");

            migrationBuilder.DropColumn(
                name: "locally_modified_at",
                table: "events");

            migrationBuilder.DropColumn(
                name: "missed_syncs",
                table: "events");
        }
    }
}
