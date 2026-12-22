using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace SCalendarPlus.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AddEmbeddedCalendars : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<bool>(
                name: "embed",
                table: "share_links",
                type: "boolean",
                nullable: false,
                defaultValue: false);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "embed",
                table: "share_links");
        }
    }
}
