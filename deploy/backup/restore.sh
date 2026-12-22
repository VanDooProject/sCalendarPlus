#!/usr/bin/env bash
# Restore a sCalendarPlus backup into a running PostgreSQL container (docs/deployment/runbook.md §3).
#
#   deploy/backup/restore.sh <dump-file> <postgres-container> [--yes]
#   deploy/backup/restore.sh --erasures <file> <postgres-container>
#
#   <dump-file>           encrypted backup (.age, needs BACKUP_KEY_FILE) or plain pg_dump custom format
#   <postgres-container>  name of the container; on Coolify the UUID of the database resource
#   --yes                 don't ask before replacing the live database
#   --erasures <file>     only load a list of final deletions that an earlier restore could not load
#
# The dump goes into a new database next to the live one, is checked there, and only then the two are renamed. If
# anything fails before that, the live database is untouched. The replaced database is kept as <name>_before_<time>
# until you drop it. Stop api and worker first and redeploy afterwards (that runs `migrate`).
#
# Accounts and data that were deleted for good after the backup must not come back. The table `erasures` lists them;
# its rows are copied from the live database into the restored one, and the next deploy deletes the data again.
#
#   BACKUP_KEY_FILE       private age key for encrypted backups
#   ERASURES_FROM         newer backup to take the deletions from, when the live database is lost
#   BACKUP_IMAGE          image that decrypts if `age` is not installed (default: the published backup image)
#   DB_NAME, DB_USER      default: POSTGRES_DB and POSTGRES_USER of the container
set -euo pipefail

usage() { sed -n '4,10p' "$0" | sed 's/^# \{0,1\}//' >&2; exit 2; }
step() { printf '\n==> %s\n' "$*"; }
fail() { printf 'error: %s\n' "$*" >&2; exit 1; }

[ $# -ge 2 ] || usage
only_erasures=
if [ "$1" = --erasures ]; then
  [ $# -eq 3 ] || usage
  only_erasures="$2"
  set -- "$2" "$3"
fi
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
work="$(mktemp -d)" # mode 700: holds the decrypted dump
trap 'rm -rf "$work"' EXIT

# decrypt <file> <name>: sets `plain` to a readable dump
decrypt() {
  plain="$1"
  grep -aqx age-encryption.org/v1 <(head -c 21 "$1") || return 0
  [ -s "${BACKUP_KEY_FILE:-}" ] || fail "$1 is encrypted: set BACKUP_KEY_FILE to the file with the private key"
  plain="$work/$2"
  if command -v age > /dev/null; then
    age --decrypt --identity "$BACKUP_KEY_FILE" "$1" > "$plain"
  else
    docker run --rm -i --network none --user 0 -v "$(realpath "$BACKUP_KEY_FILE"):/key:ro" \
      "${BACKUP_IMAGE:-ghcr.io/vandooproject/scalenderplus-backup:latest}" decrypt /key < "$1" > "$plain"
  fi || fail "could not decrypt $1: wrong key or damaged file"
}

# Final deletions as COPY text (kind, subject_id, erased_at); empty when the source doesn't have the table yet.
has_erasures() { [ "$(echo "SELECT to_regclass('public.erasures') IS NOT NULL" | sql "$1")" = t ]; }
load_erasures() { # <file> <database>
  {
    echo 'BEGIN; CREATE TEMP TABLE erasures_in (kind text, subject_id uuid, erased_at timestamptz) ON COMMIT DROP;'
    echo 'COPY erasures_in FROM STDIN;'
    cat "$1"
    echo '\.'
    echo 'INSERT INTO erasures (kind, subject_id, erased_at) SELECT kind, subject_id, erased_at FROM erasures_in ON CONFLICT DO NOTHING;'
    echo 'COMMIT;'
  } | sql "$2"
}
if [ -n "$only_erasures" ]; then
  has_erasures "$DB_NAME" || fail "$DB_NAME has no table erasures: deploy the current release first"
  load_erasures "$only_erasures" "$DB_NAME"
  echo "Loaded $(wc -l < "$only_erasures") deletions. Now run: docker exec <api-container> dotnet SCalendarPlus.Api.dll reapply-erasures"
  exit 0
fi

cleanup() {
  rm -rf "$work"
  if [ "${swapped:-false}" = false ]; then
    echo "DROP DATABASE IF EXISTS \"$new\" WITH (FORCE)" | sql template1 || true
    echo "The live database $DB_NAME was not changed." >&2
  fi
}

step "Checking $dump"
decrypt "$dump" backup.dmp
sha256sum "$dump"
dump="$plain"
docker exec -i "$container" pg_restore --list < "$dump" > /dev/null || fail "not a readable pg_dump custom-format archive"
if [ -n "${ERASURES_FROM:-}" ]; then
  [ -s "$ERASURES_FROM" ] || fail "$ERASURES_FROM does not exist or is empty"
  decrypt "$ERASURES_FROM" newer.dmp
  docker exec -i "$container" pg_restore --data-only --table=erasures -f - < "$plain" > "$work/newer.sql" || fail "cannot read $ERASURES_FROM"
  if grep -q '^COPY ' "$work/newer.sql" && ! grep -q '^COPY public\.erasures (kind, subject_id, erased_at) FROM stdin;$' "$work/newer.sql"; then
    fail "unexpected columns in the table erasures of $ERASURES_FROM"
  fi
  sed -n '/^COPY public\.erasures /,/^\\\.$/p' "$work/newer.sql" | sed '1d;$d' > "$work/erasures"
fi

step "Restoring into $new"
trap cleanup EXIT
echo "CREATE DATABASE \"$new\" TEMPLATE template0" | sql template1
docker exec -i "$container" pg_restore --exit-on-error --no-owner --no-acl -U "$DB_USER" -d "$new" < "$dump"
echo 'ANALYZE' | sql "$new"

step "Checking the restored data"
migration="$(echo 'SELECT max(migration_id) FROM __ef_migrations_history' | sql "$new")" || fail "no migration history: is this a sCalendarPlus backup?"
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

step "Copying the final deletions since the backup"
live="$(echo "SELECT count(*) FROM pg_database WHERE datname = '$DB_NAME'" | sql template1)"
touch "$work/erasures"
if [ "$live" = 1 ] && has_erasures "$DB_NAME"; then
  echo 'COPY (SELECT kind, subject_id, erased_at FROM erasures) TO STDOUT' | sql "$DB_NAME" >> "$work/erasures"
fi
if [ ! -s "$work/erasures" ]; then
  echo "none known"
elif has_erasures "$new"; then
  load_erasures "$work/erasures" "$new"
  echo "$(sort -u "$work/erasures" | wc -l) entries; the next deploy deletes that data again"
else
  pending="$PWD/erasures-$stamp.txt"
  cp "$work/erasures" "$pending"
  echo "The backup is older than the table erasures. Load the list after the next deploy:"
  echo "  $0 --erasures $pending $container"
fi

step "Switching databases"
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
