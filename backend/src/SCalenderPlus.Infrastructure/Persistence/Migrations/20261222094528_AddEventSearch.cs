using System;
using Microsoft.EntityFrameworkCore.Migrations;
using NodaTime;

#nullable disable

namespace SCalenderPlus.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AddEventSearch : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AlterDatabase()
                .Annotation("Npgsql:PostgresExtension:btree_gist", ",,")
                .Annotation("Npgsql:PostgresExtension:unaccent", ",,")
                .OldAnnotation("Npgsql:PostgresExtension:btree_gist", ",,");

            migrationBuilder.CreateTable(
                name: "user_event_filters",
                columns: table => new
                {
                    user_id = table.Column<Guid>(type: "uuid", nullable: false),
                    categories = table.Column<string[]>(type: "text[]", nullable: false),
                    updated_at = table.Column<Instant>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_user_event_filters", x => x.user_id);
                    table.ForeignKey(
                        name: "fk_user_event_filters_asp_net_users_user_id",
                        column: x => x.user_id,
                        principalTable: "users",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                });

            // Full-text search (EventQueryService.SearchSql). unaccent() is only STABLE because its default dictionary
            // depends on the search path; with the dictionary given explicitly the wrapper may be IMMUTABLE, which an
            // index expression needs. Names are schema-qualified: pg_dump restores with an empty search path.
            migrationBuilder.Sql(
                """
                CREATE FUNCTION event_search_vector(title text, description text, location text) RETURNS tsvector
                LANGUAGE sql IMMUTABLE PARALLEL SAFE
                AS $$ SELECT pg_catalog.to_tsvector('pg_catalog.simple'::regconfig, public.unaccent('public.unaccent'::regdictionary,
                    coalesce(title, '') || ' ' || coalesce(description, '') || ' ' || coalesce(location, ''))) $$;
                """);

            // Every word as a quoted prefix ('word':*); quotes and backslashes are removed after unaccent, which turns
            // typographic quotes into plain ones. Words without letters or digits are ignored; no words match nothing.
            migrationBuilder.Sql(
                """
                CREATE FUNCTION event_search_query(words text[]) RETURNS tsquery
                LANGUAGE sql STABLE PARALLEL SAFE
                AS $$ SELECT pg_catalog.to_tsquery('pg_catalog.simple'::regconfig, string_agg(
                    '''' || translate(public.unaccent('public.unaccent'::regdictionary, word), '''\', '  ') || ''':*', ' & '))
                    FROM unnest(words) AS word $$;
                """);
            migrationBuilder.Sql("CREATE INDEX ix_events_search ON events USING gin (event_search_vector(title, description, location)) WHERE deleted_at IS NULL;");
            migrationBuilder.Sql("CREATE INDEX ix_event_exceptions_search ON event_exceptions USING gin (event_search_vector(title, description, location));");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql("DROP INDEX ix_event_exceptions_search;");
            migrationBuilder.Sql("DROP INDEX ix_events_search;");
            migrationBuilder.Sql("DROP FUNCTION event_search_query(text[]);");
            migrationBuilder.Sql("DROP FUNCTION event_search_vector(text, text, text);");

            migrationBuilder.DropTable(
                name: "user_event_filters");

            migrationBuilder.AlterDatabase()
                .Annotation("Npgsql:PostgresExtension:btree_gist", ",,")
                .OldAnnotation("Npgsql:PostgresExtension:btree_gist", ",,")
                .OldAnnotation("Npgsql:PostgresExtension:unaccent", ",,");
        }
    }
}
