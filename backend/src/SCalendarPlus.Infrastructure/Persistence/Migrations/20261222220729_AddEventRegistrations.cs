using System;
using Microsoft.EntityFrameworkCore.Migrations;
using NodaTime;

#nullable disable

namespace SCalendarPlus.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AddEventRegistrations : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "ix_bookings_event_id",
                table: "bookings");

            migrationBuilder.AddColumn<string>(
                name: "host_message",
                table: "bookings",
                type: "character varying(1000)",
                maxLength: 1000,
                nullable: true);

            migrationBuilder.AddColumn<LocalDateTime>(
                name: "recurrence_id",
                table: "bookings",
                type: "timestamp without time zone",
                nullable: true);

            migrationBuilder.AddColumn<bool>(
                name: "registration",
                table: "bookings",
                type: "boolean",
                nullable: false,
                defaultValue: false);

            migrationBuilder.AddColumn<short>(
                name: "status",
                table: "bookings",
                type: "smallint",
                nullable: false,
                defaultValue: (short)0);

            migrationBuilder.AddColumn<short>(
                name: "kind",
                table: "booking_pages",
                type: "smallint",
                nullable: false,
                defaultValue: (short)0);

            migrationBuilder.AddColumn<int>(
                name: "max_attendees",
                table: "booking_pages",
                type: "integer",
                nullable: true);

            migrationBuilder.AddColumn<bool>(
                name: "requires_approval",
                table: "booking_pages",
                type: "boolean",
                nullable: false,
                defaultValue: false);

            migrationBuilder.AddColumn<bool>(
                name: "waitlist",
                table: "booking_pages",
                type: "boolean",
                nullable: false,
                defaultValue: false);

            migrationBuilder.CreateTable(
                name: "booking_page_events",
                columns: table => new
                {
                    page_id = table.Column<Guid>(type: "uuid", nullable: false),
                    event_id = table.Column<Guid>(type: "uuid", nullable: false),
                    max_attendees = table.Column<int>(type: "integer", nullable: true),
                    created_at = table.Column<Instant>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_booking_page_events", x => new { x.page_id, x.event_id });
                    table.ForeignKey(
                        name: "fk_booking_page_events_booking_pages_page_id",
                        column: x => x.page_id,
                        principalTable: "booking_pages",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                    table.ForeignKey(
                        name: "fk_booking_page_events_events_event_id",
                        column: x => x.event_id,
                        principalTable: "events",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateIndex(
                name: "ix_bookings_event_id",
                table: "bookings",
                column: "event_id",
                unique: true,
                filter: "NOT registration");

            migrationBuilder.CreateIndex(
                name: "ix_bookings_event_id_recurrence_id",
                table: "bookings",
                columns: new[] { "event_id", "recurrence_id" },
                filter: "registration");

            migrationBuilder.CreateIndex(
                name: "ix_booking_page_events_event_id",
                table: "booking_page_events",
                column: "event_id",
                unique: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "booking_page_events");

            migrationBuilder.DropIndex(
                name: "ix_bookings_event_id",
                table: "bookings");

            migrationBuilder.DropIndex(
                name: "ix_bookings_event_id_recurrence_id",
                table: "bookings");

            migrationBuilder.DropColumn(
                name: "host_message",
                table: "bookings");

            migrationBuilder.DropColumn(
                name: "recurrence_id",
                table: "bookings");

            migrationBuilder.DropColumn(
                name: "registration",
                table: "bookings");

            migrationBuilder.DropColumn(
                name: "status",
                table: "bookings");

            migrationBuilder.DropColumn(
                name: "kind",
                table: "booking_pages");

            migrationBuilder.DropColumn(
                name: "max_attendees",
                table: "booking_pages");

            migrationBuilder.DropColumn(
                name: "requires_approval",
                table: "booking_pages");

            migrationBuilder.DropColumn(
                name: "waitlist",
                table: "booking_pages");

            migrationBuilder.CreateIndex(
                name: "ix_bookings_event_id",
                table: "bookings",
                column: "event_id",
                unique: true);
        }
    }
}
