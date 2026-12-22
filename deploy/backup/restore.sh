#!/usr/bin/env bash
# Restore a sCalenderPlus backup into a running PostgreSQL container (docs/deployment/runbook.md §3).
#
#   deploy/backup/restore.sh <dump-file> <postgres-container> [--yes]
#
#   <dump-file>           pg_dump custom format (`pg_dump -Fc`), which is what Coolify's scheduled backups write
#   <postgres-container>  name of the container; on Coolify the UUID of the database resource
#   --yes                 don't ask before replacing the live database
#
# The dump goes into a new database next to the live one, is checked there, and only then the two are renamed. If
# anything fails before that, the live database is untouched. The replaced database is kept as <name>_before_<time>
# until you drop it. Stop api and worker first and redeploy afterwards (that runs `migrate`).
#
#   DB_NAME, DB_USER      default: POSTGRES_DB and POSTGRES_USER of the container
set -euo pipefail

usage() { sed -n '4,8p' "$0" | sed 's/^# \{0,1\}//' >&2; exit 2; }
step() { printf '\n==> %s\n' "$*"; }
fail() { printf 'error: %s\n' "$*" >&2; exit 1; }

[ $# -ge 2 ] || usage
dump="$1"
container="$2"
confirmed="${3:-}"
[ -z "$confirmed" ] || [ "$confirmed" = --yes ] || usage
[ -s "$dump" ] || fail "$dump does not exist or is empty"
[ "$(docker inspect -f '{{.State.Running}}' "$container" 2>/dev/null)" = true ] || fail "container $container is not running"

env_of() { docker exec "$container" printenv "$1" || true; }
DB_USER="${DB_USER:-$(env_of POSTGRES_USER)}"
DB_USER="${DB_USER:-postgres}"
DB_NAME="${DB_NAME:-$(env_of POSTGRES_DB)}"
DB_NAME="${DB_NAME:-$DB_USER}"
[[ "$DB_NAME" =~ ^[A-Za-z0-9_]{1,40}$ ]] || fail "unexpected database name: $DB_NAME"
stamp="$(date -u +%Y%m%d%H%M%S)"
new="${DB_NAME}_restore_$stamp"
old="${DB_NAME}_before_$stamp"

# psql on the container's local socket; the maintenance database is template1 (`postgres` may be the live one).
sql() { docker exec -i "$container" psql -X -q -v ON_ERROR_STOP=1 -At -U "$DB_USER" -d "$1"; }
cleanup() {
  if [ "${swapped:-false}" = false ]; then
    echo "DROP DATABASE IF EXISTS \"$new\" WITH (FORCE)" | sql template1 || true
    echo "The live database $DB_NAME was not changed." >&2
  fi
}

step "Checking $dump"
docker exec -i "$container" pg_restore --list < "$dump" > /dev/null || fail "not a readable pg_dump custom-format archive"
sha256sum "$dump"

step "Restoring into $new"
trap cleanup EXIT
echo "CREATE DATABASE \"$new\" TEMPLATE template0" | sql template1
docker exec -i "$container" pg_restore --exit-on-error --no-owner --no-acl -U "$DB_USER" -d "$new" < "$dump"
echo 'ANALYZE' | sql "$new"

step "Checking the restored data"
migration="$(echo 'SELECT max(migration_id) FROM __ef_migrations_history' | sql "$new")" || fail "no migration history: is this a sCalenderPlus backup?"
[ -n "$migration" ] || fail "the migration history is empty"
echo "last migration: $migration"
sql "$new" <<'SQL'
SELECT 'users: ' || count(*) FROM users;
SELECT 'calendars: ' || count(*) FROM calendars;
SELECT 'events: ' || count(*) FROM events;
SELECT 'newest audit entry: ' || coalesce(max(at)::text, 'none') FROM audit_events;
SQL

if [ "$confirmed" != --yes ]; then
  printf '\nReplace database "%s" in %s with this backup? Type the database name: ' "$DB_NAME" "$container"
  read -r answer
  [ "$answer" = "$DB_NAME" ] || fail "cancelled"
fi

step "Switching databases"
live="$(echo "SELECT count(*) FROM pg_database WHERE datname = '$DB_NAME'" | sql template1)"
if [ "$live" = 1 ]; then
  sql template1 <<SQL
ALTER DATABASE "$DB_NAME" WITH ALLOW_CONNECTIONS false;
SELECT FROM (SELECT pg_terminate_backend(pid) FROM pg_stat_activity WHERE datname = '$DB_NAME') t;
SQL
fi
# One transaction: afterwards either both names changed or none.
if ! {
  echo 'BEGIN;'
  if [ "$live" = 1 ]; then echo "ALTER DATABASE \"$DB_NAME\" RENAME TO \"$old\";"; fi
  echo "ALTER DATABASE \"$new\" RENAME TO \"$DB_NAME\";"
  echo 'COMMIT;'
} | sql template1; then
  if [ "$live" = 1 ]; then echo "ALTER DATABASE \"$DB_NAME\" WITH ALLOW_CONNECTIONS true" | sql template1; fi
  fail "could not rename the databases"
fi
swapped=true

step "Done: $DB_NAME now holds the backup"
if [ "$live" = 1 ] && [ -z "${RESTORE_DRILL:-}" ]; then
  cat <<EOF
Redeploy the application now (runs migrate). The previous database is kept as $old, closed for connections.
Drop it once everything works:
  docker exec $container psql -U $DB_USER -d template1 -c 'DROP DATABASE "$old"'
EOF
fi
