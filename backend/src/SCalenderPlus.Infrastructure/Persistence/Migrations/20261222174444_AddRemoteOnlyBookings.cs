using System;
using Microsoft.EntityFrameworkCore.Migrations;
using NodaTime;

#nullable disable

namespace SCalenderPlus.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AddRemoteOnlyBookings : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<Instant>(
                name: "remote_confirmed_at",
                table: "bookings",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "remote_href",
                table: "bookings",
                type: "character varying(2100)",
                maxLength: 2100,
                nullable: true);

            migrationBuilder.AddColumn<Guid>(
                name: "remote_link_id",
                table: "bookings",
                type: "uuid",
                nullable: true);

            migrationBuilder.AddColumn<Guid>(
                name: "remote_link_id",
                table: "booking_pages",
                type: "uuid",
                nullable: true);

            migrationBuilder.AddColumn<bool>(
                name: "remote_only",
                table: "booking_pages",
                type: "boolean",
                nullable: false,
                defaultValue: false);

            migrationBuilder.CreateIndex(
                name: "ix_bookings_remote_link_id_start_utc",
                table: "bookings",
                columns: new[] { "remote_link_id", "start_utc" },
                filter: "remote_link_id IS NOT NULL");

            migrationBuilder.AddCheckConstraint(
                name: "ck_bookings_remote",
                table: "bookings",
                sql: "remote_href IS NULL OR (event_id IS NULL AND name = '' AND email IS NULL)");

            migrationBuilder.CreateIndex(
                name: "ix_booking_pages_remote_link_id",
                table: "booking_pages",
                column: "remote_link_id");

            migrationBuilder.AddCheckConstraint(
                name: "ck_booking_pages_remote",
                table: "booking_pages",
                sql: "remote_only OR remote_link_id IS NULL");

            migrationBuilder.AddForeignKey(
                name: "fk_booking_pages_cal_dav_links_remote_link_id",
                table: "booking_pages",
                column: "remote_link_id",
                principalTable: "caldav_links",
                principalColumn: "id",
                onDelete: ReferentialAction.SetNull);

            migrationBuilder.AddForeignKey(
                name: "fk_bookings_cal_dav_links_remote_link_id",
                table: "bookings",
                column: "remote_link_id",
                principalTable: "caldav_links",
                principalColumn: "id",
                onDelete: ReferentialAction.SetNull);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropForeignKey(
                name: "fk_booking_pages_cal_dav_links_remote_link_id",
                table: "booking_pages");

            migrationBuilder.DropForeignKey(
                name: "fk_bookings_cal_dav_links_remote_link_id",
                table: "bookings");

            migrationBuilder.DropIndex(
                name: "ix_bookings_remote_link_id_start_utc",
                table: "bookings");

            migrationBuilder.DropCheckConstraint(
                name: "ck_bookings_remote",
                table: "bookings");

            migrationBuilder.DropIndex(
                name: "ix_booking_pages_remote_link_id",
                table: "booking_pages");

            migrationBuilder.DropCheckConstraint(
                name: "ck_booking_pages_remote",
                table: "booking_pages");

            migrationBuilder.DropColumn(
                name: "remote_confirmed_at",
                table: "bookings");

            migrationBuilder.DropColumn(
                name: "remote_href",
                table: "bookings");

            migrationBuilder.DropColumn(
                name: "remote_link_id",
                table: "bookings");

            migrationBuilder.DropColumn(
                name: "remote_link_id",
                table: "booking_pages");

            migrationBuilder.DropColumn(
                name: "remote_only",
                table: "booking_pages");
        }
    }
}
