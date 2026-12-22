using System;
using Microsoft.EntityFrameworkCore.Migrations;
using NodaTime;

#nullable disable

namespace SCalenderPlus.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AddBranding : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<short>(
                name: "add_on",
                table: "subscriptions",
                type: "smallint",
                nullable: true);

            migrationBuilder.AddColumn<short>(
                name: "add_on",
                table: "plan_grants",
                type: "smallint",
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "max_brands",
                table: "plan_grants",
                type: "integer",
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "max_pages_per_brand",
                table: "plan_grants",
                type: "integer",
                nullable: true);

            migrationBuilder.AddColumn<Guid>(
                name: "brand_id",
                table: "booking_pages",
                type: "uuid",
                nullable: true);

            migrationBuilder.CreateTable(
                name: "brands",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    owner_user_id = table.Column<Guid>(type: "uuid", nullable: true),
                    organization_id = table.Column<Guid>(type: "uuid", nullable: true),
                    name = table.Column<string>(type: "character varying(60)", maxLength: 60, nullable: false),
                    color = table.Column<string>(type: "character varying(7)", maxLength: 7, nullable: true),
                    theme = table.Column<short>(type: "smallint", nullable: false),
                    transparent_background = table.Column<bool>(type: "boolean", nullable: false),
                    imprint_url = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: true),
                    reply_to = table.Column<string>(type: "character varying(254)", maxLength: 254, nullable: true),
                    logo_hash = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: true),
                    created_by = table.Column<Guid>(type: "uuid", nullable: false),
                    created_at = table.Column<Instant>(type: "timestamp with time zone", nullable: false),
                    updated_at = table.Column<Instant>(type: "timestamp with time zone", nullable: false),
                    xmin = table.Column<uint>(type: "xid", rowVersion: true, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_brands", x => x.id);
                    table.CheckConstraint("ck_brands_one_owner", "num_nonnulls(owner_user_id, organization_id) = 1");
                    table.ForeignKey(
                        name: "fk_brands_organizations_organization_id",
                        column: x => x.organization_id,
                        principalTable: "organizations",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                    table.ForeignKey(
                        name: "fk_brands_users_owner_user_id",
                        column: x => x.owner_user_id,
                        principalTable: "users",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "brand_logos",
                columns: table => new
                {
                    brand_id = table.Column<Guid>(type: "uuid", nullable: false),
                    content_type = table.Column<string>(type: "character varying(50)", maxLength: 50, nullable: false),
                    content = table.Column<byte[]>(type: "bytea", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_brand_logos", x => x.brand_id);
                    table.ForeignKey(
                        name: "fk_brand_logos_brands_brand_id",
                        column: x => x.brand_id,
                        principalTable: "brands",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateIndex(
                name: "ix_booking_pages_brand_id",
                table: "booking_pages",
                column: "brand_id");

            migrationBuilder.CreateIndex(
                name: "ix_brands_organization_id",
                table: "brands",
                column: "organization_id");

            migrationBuilder.CreateIndex(
                name: "ix_brands_owner_user_id",
                table: "brands",
                column: "owner_user_id");

            migrationBuilder.AddForeignKey(
                name: "fk_booking_pages_brands_brand_id",
                table: "booking_pages",
                column: "brand_id",
                principalTable: "brands",
                principalColumn: "id",
                onDelete: ReferentialAction.SetNull);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropForeignKey(
                name: "fk_booking_pages_brands_brand_id",
                table: "booking_pages");

            migrationBuilder.DropTable(
                name: "brand_logos");

            migrationBuilder.DropTable(
                name: "brands");

            migrationBuilder.DropIndex(
                name: "ix_booking_pages_brand_id",
                table: "booking_pages");

            migrationBuilder.DropColumn(
                name: "add_on",
                table: "subscriptions");

            migrationBuilder.DropColumn(
                name: "add_on",
                table: "plan_grants");

            migrationBuilder.DropColumn(
                name: "max_brands",
                table: "plan_grants");

            migrationBuilder.DropColumn(
                name: "max_pages_per_brand",
                table: "plan_grants");

            migrationBuilder.DropColumn(
                name: "brand_id",
                table: "booking_pages");
        }
    }
}
