#!/usr/bin/env bash
# Restore drill without touching any real environment (docs/deployment/runbook.md §4): restores a backup into a
# throwaway PostgreSQL, migrates it with the given release and starts the api on it. Everything is removed at the end.
# The containers have no port on the host and no way out to the internet, so nothing is mailed or called.
#
#   IMAGE_TAG=1.2.3 [BACKUP_KEY_FILE=key.txt] deploy/backup/drill.sh <dump-file>
#
#   IMAGE_TAG       release to test with (default: latest)
#   IMAGE_PREFIX    default ghcr.io/vandooproject
#   POSTGRES_IMAGE  default postgres:17-alpine
#   BACKUP_KEY_FILE private key for an encrypted backup (.age)
#   DATA_PROTECTION_CERTIFICATE  value of production, if its key ring is encrypted (docs/deployment/coolify.md §4)
set -euo pipefail

[ $# -eq 1 ] || { sed -n '6,12p' "$0" | sed 's/^# \{0,1\}//' >&2; exit 2; }
here="$(cd "$(dirname "$0")" && pwd)"
api_image="${IMAGE_PREFIX:-ghcr.io/vandooproject}/scalenderplus-api:${IMAGE_TAG:-latest}"
name="scal-drill-$$"
started=$SECONDS
password="$(od -An -N16 -tx1 /dev/urandom | tr -d ' \n')"

# shellcheck disable=SC2317,SC2329 # called by the trap
cleanup() {
  code=$?
  if [ "$code" != 0 ]; then docker logs --tail 50 "$name-api" 2> /dev/null || true; fi
  docker rm -f -v "$name-api" "$name-db" > /dev/null 2>&1 || true
  docker network rm "$name" > /dev/null 2>&1 || true
  if [ "$code" != 0 ]; then echo "RESTORE DRILL FAILED" >&2; fi
}
trap cleanup EXIT

docker network create --internal "$name" > /dev/null
docker run -d --name "$name-db" --network "$name" -e POSTGRES_USER=scal -e POSTGRES_DB=scal -e POSTGRES_PASSWORD="$password" \
  "${POSTGRES_IMAGE:-postgres:17-alpine}" > /dev/null
# Over TCP: the image's init phase listens on the socket only, then restarts.
for _ in $(seq 60); do docker exec "$name-db" pg_isready -q -h 127.0.0.1 -U scal && break; sleep 1; done
docker exec "$name-db" pg_isready -q -h 127.0.0.1 -U scal

RESTORE_DRILL=1 "$here/restore.sh" "$1" "$name-db" --yes

app_env=(
  -e "ConnectionStrings__Default=Host=$name-db;Database=scal;Username=scal;Password=$password"
  -e App__PublicBaseUrl=https://drill.invalid
  -e Email__Enabled=false
  -e "DataProtection__Certificate=${DATA_PROTECTION_CERTIFICATE:-}"
)
printf '\n==> Migrating with %s\n' "$api_image"
docker run --rm --network "$name" "${app_env[@]}" "$api_image" migrate

printf '\n==> Starting the api\n'
docker run -d --name "$name-api" --network "$name" "${app_env[@]}" "$api_image" > /dev/null
ready=false
for _ in $(seq 60); do
  # The image's HEALTHCHECK, /health/ready: database reachable, schema at the version the api expects.
  if [ "$(docker inspect --format '{{.State.Health.Status}}' "$name-api")" = healthy ]; then ready=true; break; fi
  sleep 1
done
[ "$ready" = true ] || { echo "error: the api did not become ready" >&2; exit 1; }

printf '\nRESTORE DRILL PASSED in %s s (%s, %s)\n' "$((SECONDS - started))" "$(basename "$1")" "$api_image"
