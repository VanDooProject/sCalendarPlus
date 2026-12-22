#!/bin/sh
# Encrypted off-site backups (docs/deployment/coolify.md §8), the entry point of the image scalenderplus-backup.
# Each dump is encrypted for the age keys in BACKUP_AGE_RECIPIENTS before it is uploaded. The private key never comes
# here, so neither this container nor the bucket can read a backup.
#
#   backup loop             back up every BACKUP_INTERVAL_HOURS (default command; idle without BACKUP_S3_BUCKET)
#   backup now              one backup
#   backup list             the backups in the bucket, oldest first
#   backup fetch [<path>]   write a backup (default: the newest) to stdout, still encrypted
#   backup keygen           print a new key pair
#   backup decrypt <key>    stdin to stdout, with the private key in the file <key>
#   backup healthcheck      fails when backups are on and the last one is too old
#
# Kept in the bucket: recent/ 7 days, weekly/ 28 days, monthly/ BACKUP_KEEP_DAYS (default 180).
set -eu
# busybox ash has pipefail; other shells without it skip the line.
# shellcheck disable=SC3040
(set -o pipefail) 2> /dev/null && set -o pipefail

dir="${BACKUP_DIR:-/backup}"
interval="${BACKUP_INTERVAL_HOURS:-6}"
keep="${BACKUP_KEEP_DAYS:-180}"
bucket="${BACKUP_S3_BUCKET:-}"
root="s3:$bucket/${BACKUP_S3_PREFIX:-scalenderplus}"

export RCLONE_CONFIG=/dev/null
export RCLONE_CONFIG_S3_TYPE=s3
export RCLONE_CONFIG_S3_PROVIDER=Other
export RCLONE_CONFIG_S3_ENDPOINT="${BACKUP_S3_ENDPOINT:-}"
export RCLONE_CONFIG_S3_REGION="${BACKUP_S3_REGION:-}"
export RCLONE_CONFIG_S3_ACCESS_KEY_ID="${BACKUP_S3_ACCESS_KEY:-}"
export RCLONE_CONFIG_S3_SECRET_ACCESS_KEY="${BACKUP_S3_SECRET_KEY:-}"
export RCLONE_CONFIG_S3_NO_CHECK_BUCKET=true

log() { echo "$(date -u +%Y-%m-%dT%H:%M:%SZ) $*" >&2; }
fail() { log "error: $*"; exit 1; }
need_bucket() { [ -n "$bucket" ] || fail "BACKUP_S3_BUCKET is not set"; }
number() { case "$2" in '' | *[!0-9]* | 0) fail "$1 must be a positive number" ;; esac; }

# Undoes the percent-encoding of a URL part.
decode() { printf '%b' "$(printf '%s' "$1" | sed 's/\\/\\0134/g; s/%\([0-9A-Fa-f][0-9A-Fa-f]\)/\\x\1/g')"; }

# Sets PG* from the application's connection: a postgres:// URL or an Npgsql connection string
# (Host=…;Port=…;Database=…;Username=…;Password=…). As variables and not as an argument of pg_dump, because
# every user of the server can read the arguments of a process.
connection() {
  url="$(printf '%s' "${DATABASE_URL:-}" | tr -d '[:space:]')"
  case "$url" in
    '') fail "DATABASE_URL is not set" ;;
    postgres://* | postgresql://*) from_url "${url#*://}" ;;
    *) from_pairs "$DATABASE_URL" ;;
  esac
}

# user:password@host:port/database?sslmode=…
from_url() {
  query=''
  case "$1" in *\?*) query="${1#*\?}" ;; esac
  address="${1%%\?*}"
  case "$address" in
    */*) PGDATABASE="$(decode "${address#*/}")"; export PGDATABASE; address="${address%%/*}" ;;
  esac
  case "$address" in
    *@*)
      user="${address%@*}"
      address="${address##*@}"
      PGUSER="$(decode "${user%%:*}")"
      export PGUSER
      case "$user" in *:*) PGPASSWORD="$(decode "${user#*:}")"; export PGPASSWORD ;; esac
      ;;
  esac
  case "$address" in
    *:*) export PGHOST="${address%:*}" PGPORT="${address##*:}" ;;
    *) export PGHOST="$address" ;;
  esac
  [ -n "$PGHOST" ] || fail "DATABASE_URL has no host"
  old_ifs="$IFS"; IFS='&'; set -f
  for pair in $query; do
    case "$pair" in sslmode=*) export PGSSLMODE="${pair#*=}" ;; esac
  done
  IFS="$old_ifs"; set +f
}

from_pairs() {
  old_ifs="$IFS"; IFS=';'; set -f
  for pair in $1; do
    value="${pair#*=}"
    case "$value" in
      \'*\' | \"*\") value="${value#?}"; value="${value%?}" ;;
      \"* | \'*) fail "a quoted value with ; in DATABASE_URL is not supported, use a postgres:// URL" ;;
    esac
    case "$(echo "${pair%%=*}" | tr -d ' ' | tr '[:upper:]' '[:lower:]')" in
      host | server) export PGHOST="$value" ;;
      port) export PGPORT="$value" ;;
      database | db) export PGDATABASE="$value" ;;
      username | userid | user) export PGUSER="$value" ;;
      password) export PGPASSWORD="$value" ;;
    esac
  done
  IFS="$old_ifs"; set +f
}

# "<path>" of every backup, oldest first (the names start with the time).
list() { rclone lsf --recursive --files-only --include '*.dmp.age' "$root" | sort -t/ -k2; }

now() {
  need_bucket
  number BACKUP_KEEP_DAYS "$keep"
  [ -n "${BACKUP_AGE_RECIPIENTS:-}" ] || fail "BACKUP_AGE_RECIPIENTS is not set: backups are only uploaded encrypted"
  connection
  set --
  for recipient in $BACKUP_AGE_RECIPIENTS; do set -- "$@" -r "$recipient"; done
  file="$(date -u +%Y%m%dT%H%M%SZ).dmp.age"
  rm -f "$dir"/*.dmp.age # left over from an interrupted run
  # First to disk: an upload straight from the pipe would leave a cut-off object when pg_dump fails.
  if ! pg_dump --format=custom --no-password | age "$@" > "$dir/$file"; then
    rm -f "$dir/$file"
    fail "the dump failed"
  fi

  upload recent "$file"
  # A weekly and a monthly copy when the newest one there is due.
  [ -n "$(rclone lsf --max-age 167h "$root/weekly" 2> /dev/null || true)" ] || upload weekly "$file"
  [ -n "$(rclone lsf --max-age 719h "$root/monthly" 2> /dev/null || true)" ] || upload monthly "$file"
  log "backup $file uploaded ($(wc -c < "$dir/$file") bytes)"
  rm -f "$dir/$file"
  date +%s > "$dir/last-success"

  # Only after a successful backup, so that a broken setup never runs the bucket empty.
  expire recent 7
  expire weekly 28
  expire monthly "$keep"
}

upload() { rclone copyto --retries 5 "$dir/$2" "$root/$1/$2" || fail "the upload to $1/ failed"; }
expire() { rclone delete --min-age "${2}d" --include '*.dmp.age' "$root/$1" || log "warning: could not delete old backups in $1/"; }

last_success() { cat "$dir/last-success" 2> /dev/null || echo 0; }

case "${1:-loop}" in
  loop)
    if [ -z "$bucket" ]; then
      log "BACKUP_S3_BUCKET is not set: no backups"
      exec sleep infinity
    fi
    number BACKUP_INTERVAL_HOURS "$interval"
    while true; do
      wait=$(($(last_success) + interval * 3600 - $(date +%s)))
      if [ "$wait" -le 0 ]; then
        # A new process, so that a failure ends the attempt but not the loop.
        if "$0" now; then continue; fi
        wait=600
      fi
      sleep "$wait" &
      wait $!
    done
    ;;
  now) now ;;
  list) need_bucket; list ;;
  fetch)
    need_bucket
    path="${2:-$(list | tail -n 1)}"
    [ -n "$path" ] || fail "there are no backups in the bucket"
    log "fetching $path"
    rclone cat "$root/$path"
    ;;
  keygen) age-keygen ;;
  decrypt) age --decrypt --identity "${2:?key file}" ;;
  healthcheck)
    [ -n "$bucket" ] || exit 0
    [ $(($(date +%s) - $(last_success))) -lt $(((interval * 2 + 1) * 3600)) ] || fail "the last successful backup is too old"
    ;;
  *) sed -n '6,12p' "$0" | sed 's/^# *//' >&2; exit 2 ;;
esac
