using Microsoft.EntityFrameworkCore.Migrations;
using NodaTime;

#nullable disable

namespace SCalenderPlus.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AddDigests : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<int>(
                name: "digest",
                table: "notification_preferences",
                type: "integer",
                nullable: false,
                defaultValue: 0);

            migrationBuilder.AddColumn<Instant>(
                name: "digest_next_at",
                table: "notification_preferences",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.AddColumn<Instant>(
                name: "digest_since",
                table: "notification_preferences",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.CreateIndex(
                name: "ix_notification_preferences_digest_next_at",
                table: "notification_preferences",
                column: "digest_next_at",
                filter: "digest_next_at IS NOT NULL");

            migrationBuilder.CreateIndex(
                name: "ix_events_calendar_id_updated_at",
                table: "events",
                columns: new[] { "calendar_id", "updated_at" });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "ix_notification_preferences_digest_next_at",
                table: "notification_preferences");

            migrationBuilder.DropIndex(
                name: "ix_events_calendar_id_updated_at",
                table: "events");

            migrationBuilder.DropColumn(
                name: "digest",
                table: "notification_preferences");

            migrationBuilder.DropColumn(
                name: "digest_next_at",
                table: "notification_preferences");

            migrationBuilder.DropColumn(
                name: "digest_since",
                table: "notification_preferences");
        }
    }
}
