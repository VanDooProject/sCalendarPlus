using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace SCalenderPlus.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AddChangeFeed : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "overrides_before",
                table: "calendar_changes",
                type: "jsonb",
                nullable: true);

            migrationBuilder.AddColumn<ulong>(
                name: "xid",
                table: "calendar_changes",
                type: "xid8",
                nullable: false,
                defaultValueSql: "pg_current_xact_id()");

            migrationBuilder.CreateIndex(
                name: "ix_calendar_changes_calendar_id_xid_seq",
                table: "calendar_changes",
                columns: new[] { "calendar_id", "xid", "seq" });

            migrationBuilder.CreateIndex(
                name: "ix_calendar_changes_event_id_xid_seq",
                table: "calendar_changes",
                columns: new[] { "event_id", "xid", "seq" });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "ix_calendar_changes_calendar_id_xid_seq",
                table: "calendar_changes");

            migrationBuilder.DropIndex(
                name: "ix_calendar_changes_event_id_xid_seq",
                table: "calendar_changes");

            migrationBuilder.DropColumn(
                name: "overrides_before",
                table: "calendar_changes");

            migrationBuilder.DropColumn(
                name: "xid",
                table: "calendar_changes");
        }
    }
}
