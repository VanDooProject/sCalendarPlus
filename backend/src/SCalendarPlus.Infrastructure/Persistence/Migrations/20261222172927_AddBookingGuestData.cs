using Microsoft.EntityFrameworkCore.Migrations;
using NodaTime;

#nullable disable

namespace SCalendarPlus.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AddBookingGuestData : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "client_ip",
                table: "bookings",
                type: "character varying(50)",
                maxLength: 50,
                nullable: true);

            migrationBuilder.AddColumn<bool>(
                name: "customer",
                table: "bookings",
                type: "boolean",
                nullable: false,
                defaultValue: false);

            migrationBuilder.AddColumn<Instant>(
                name: "customer_ended_at",
                table: "bookings",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "controller",
                table: "booking_pages",
                type: "character varying(300)",
                maxLength: 300,
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "guest_data_days",
                table: "booking_pages",
                type: "integer",
                nullable: false,
                defaultValue: 90);

            migrationBuilder.AddColumn<bool>(
                name: "name_in_event",
                table: "booking_pages",
                type: "boolean",
                nullable: false,
                defaultValue: false);

            migrationBuilder.AddColumn<string>(
                name: "privacy_url",
                table: "booking_pages",
                type: "character varying(500)",
                maxLength: 500,
                nullable: true);

            migrationBuilder.CreateIndex(
                name: "ix_bookings_client_ip_created_at",
                table: "bookings",
                columns: new[] { "client_ip", "created_at" },
                filter: "client_ip IS NOT NULL");

            migrationBuilder.CreateIndex(
                name: "ix_bookings_end_utc",
                table: "bookings",
                column: "end_utc",
                filter: "NOT customer");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "ix_bookings_client_ip_created_at",
                table: "bookings");

            migrationBuilder.DropIndex(
                name: "ix_bookings_end_utc",
                table: "bookings");

            migrationBuilder.DropColumn(
                name: "client_ip",
                table: "bookings");

            migrationBuilder.DropColumn(
                name: "customer",
                table: "bookings");

            migrationBuilder.DropColumn(
                name: "customer_ended_at",
                table: "bookings");

            migrationBuilder.DropColumn(
                name: "controller",
                table: "booking_pages");

            migrationBuilder.DropColumn(
                name: "guest_data_days",
                table: "booking_pages");

            migrationBuilder.DropColumn(
                name: "name_in_event",
                table: "booking_pages");

            migrationBuilder.DropColumn(
                name: "privacy_url",
                table: "booking_pages");
        }
    }
}
