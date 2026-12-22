using System;
using Microsoft.EntityFrameworkCore.Migrations;
using NodaTime;

#nullable disable

namespace SCalendarPlus.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AddCalDavClient : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "caldav_connections",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    user_id = table.Column<Guid>(type: "uuid", nullable: false),
                    name = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: false),
                    server_url = table.Column<string>(type: "character varying(2000)", maxLength: 2000, nullable: false),
                    username = table.Column<string>(type: "character varying(320)", maxLength: 320, nullable: false),
                    protected_password = table.Column<string>(type: "character varying(4000)", maxLength: 4000, nullable: false),
                    needs_reconnect = table.Column<bool>(type: "boolean", nullable: false),
                    created_at = table.Column<Instant>(type: "timestamp with time zone", nullable: false),
                    updated_at = table.Column<Instant>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_caldav_connections", x => x.id);
                    table.ForeignKey(
                        name: "fk_caldav_connections_users_user_id",
                        column: x => x.user_id,
                        principalTable: "users",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "caldav_links",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    connection_id = table.Column<Guid>(type: "uuid", nullable: false),
                    url = table.Column<string>(type: "character varying(2000)", maxLength: 2000, nullable: false),
                    name = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false),
                    mode = table.Column<short>(type: "smallint", nullable: false),
                    calendar_id = table.Column<Guid>(type: "uuid", nullable: true),
                    send_restricted = table.Column<bool>(type: "boolean", nullable: false),
                    c_tag = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: true),
                    last_listed_at = table.Column<Instant>(type: "timestamp with time zone", nullable: true),
                    sent_seq = table.Column<long>(type: "bigint", nullable: true),
                    next_run_at = table.Column<Instant>(type: "timestamp with time zone", nullable: false),
                    last_run_at = table.Column<Instant>(type: "timestamp with time zone", nullable: true),
                    last_success_at = table.Column<Instant>(type: "timestamp with time zone", nullable: true),
                    last_error = table.Column<string>(type: "character varying(50)", maxLength: 50, nullable: true),
                    consecutive_failures = table.Column<int>(type: "integer", nullable: false),
                    pending_deletions = table.Column<int>(type: "integer", nullable: false),
                    created_at = table.Column<Instant>(type: "timestamp with time zone", nullable: false),
                    updated_at = table.Column<Instant>(type: "timestamp with time zone", nullable: false),
                    xmin = table.Column<uint>(type: "xid", rowVersion: true, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_caldav_links", x => x.id);
                    table.CheckConstraint("ck_caldav_links_live_only", "(mode = 2) = (calendar_id IS NULL)");
                    table.CheckConstraint("ck_caldav_links_mode", "mode BETWEEN 0 AND 2");
                    table.ForeignKey(
                        name: "fk_caldav_links_caldav_connections_connection_id",
                        column: x => x.connection_id,
                        principalTable: "caldav_connections",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                    table.ForeignKey(
                        name: "fk_caldav_links_calendars_calendar_id",
                        column: x => x.calendar_id,
                        principalTable: "calendars",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "caldav_linked_events",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    link_id = table.Column<Guid>(type: "uuid", nullable: false),
                    href = table.Column<string>(type: "character varying(1000)", maxLength: 1000, nullable: false),
                    event_id = table.Column<Guid>(type: "uuid", nullable: true),
                    e_tag = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: true),
                    @base = table.Column<string>(name: "base", type: "text", nullable: true),
                    sent_from_here = table.Column<bool>(type: "boolean", nullable: false),
                    skipped = table.Column<string>(type: "character varying(50)", maxLength: 50, nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_caldav_linked_events", x => x.id);
                    table.ForeignKey(
                        name: "fk_caldav_linked_events_caldav_links_link_id",
                        column: x => x.link_id,
                        principalTable: "caldav_links",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                    table.ForeignKey(
                        name: "fk_caldav_linked_events_events_event_id",
                        column: x => x.event_id,
                        principalTable: "events",
                        principalColumn: "id",
                        onDelete: ReferentialAction.SetNull);
                });

            migrationBuilder.CreateIndex(
                name: "ix_caldav_connections_user_id",
                table: "caldav_connections",
                column: "user_id");

            migrationBuilder.CreateIndex(
                name: "ix_caldav_linked_events_event_id",
                table: "caldav_linked_events",
                column: "event_id");

            migrationBuilder.CreateIndex(
                name: "ix_caldav_linked_events_link_id_event_id",
                table: "caldav_linked_events",
                columns: new[] { "link_id", "event_id" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ix_caldav_linked_events_link_id_href",
                table: "caldav_linked_events",
                columns: new[] { "link_id", "href" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ix_caldav_links_calendar_id",
                table: "caldav_links",
                column: "calendar_id",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ix_caldav_links_connection_id_url",
                table: "caldav_links",
                columns: new[] { "connection_id", "url" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ix_caldav_links_next_run_at",
                table: "caldav_links",
                column: "next_run_at",
                filter: "mode <> 2");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "caldav_linked_events");

            migrationBuilder.DropTable(
                name: "caldav_links");

            migrationBuilder.DropTable(
                name: "caldav_connections");
        }
    }
}
