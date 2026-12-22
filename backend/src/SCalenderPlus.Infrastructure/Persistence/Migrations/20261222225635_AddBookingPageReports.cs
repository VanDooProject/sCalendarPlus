using System;
using Microsoft.EntityFrameworkCore.Migrations;
using NodaTime;

#nullable disable

namespace SCalenderPlus.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AddBookingPageReports : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<Instant>(
                name: "taken_down_at",
                table: "booking_pages",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.AlterColumn<Guid>(
                name: "share_link_id",
                table: "abuse_reports",
                type: "uuid",
                nullable: true,
                oldClrType: typeof(Guid),
                oldType: "uuid");

            migrationBuilder.AddColumn<Guid>(
                name: "booking_page_id",
                table: "abuse_reports",
                type: "uuid",
                nullable: true);

            migrationBuilder.CreateIndex(
                name: "ix_abuse_reports_booking_page_id",
                table: "abuse_reports",
                column: "booking_page_id");

            migrationBuilder.AddCheckConstraint(
                name: "ck_abuse_reports_target",
                table: "abuse_reports",
                sql: "num_nonnulls(share_link_id, booking_page_id) = 1");

            migrationBuilder.AddForeignKey(
                name: "fk_abuse_reports_booking_pages_booking_page_id",
                table: "abuse_reports",
                column: "booking_page_id",
                principalTable: "booking_pages",
                principalColumn: "id",
                onDelete: ReferentialAction.Cascade);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropForeignKey(
                name: "fk_abuse_reports_booking_pages_booking_page_id",
                table: "abuse_reports");

            migrationBuilder.DropIndex(
                name: "ix_abuse_reports_booking_page_id",
                table: "abuse_reports");

            migrationBuilder.DropCheckConstraint(
                name: "ck_abuse_reports_target",
                table: "abuse_reports");

            migrationBuilder.DropColumn(
                name: "taken_down_at",
                table: "booking_pages");

            migrationBuilder.DropColumn(
                name: "booking_page_id",
                table: "abuse_reports");

            migrationBuilder.AlterColumn<Guid>(
                name: "share_link_id",
                table: "abuse_reports",
                type: "uuid",
                nullable: false,
                defaultValue: new Guid("00000000-0000-0000-0000-000000000000"),
                oldClrType: typeof(Guid),
                oldType: "uuid",
                oldNullable: true);
        }
    }
}
