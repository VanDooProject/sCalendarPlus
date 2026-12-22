#!/usr/bin/env bash
# Builds services of docker-compose.yml the way Coolify does with its default settings:
# - every compose variable is passed as a build arg, unset ones with an empty value;
# - an `ARG` for each of them is inserted after every line of the Dockerfile that starts with `FROM`.
# Fails if the build does, or if the value of a secret ends up in the image.
#
#   deploy/coolify/test-build.sh [service…]   (default: api worker web backup)
set -euo pipefail

root=$(cd "$(dirname "$0")/../.." && pwd)
services=("$@")
[ ${#services[@]} -gt 0 ] || services=(api worker web backup)
secret=coolify-secret-canary

# Coolify edits the Dockerfiles in its clone; do the same in a copy.
work=$(mktemp -d)
trap 'rm -rf "${work:?}"' EXIT
(cd "$root" && git ls-files -z | tar --create --null --files-from=-) | tar --extract --directory="$work"
compose=$work/deploy/coolify/docker-compose.yml

mapfile -t variables < <(grep -v '^ *#' "$compose" | grep -oE '\$\{[A-Z_]+' | cut -c3- | sort -u)
build_args=()
for name in "${variables[@]}"; do
  case $name in
    APP_URL) value=https://coolify.example.com ;; # required
    DATABASE_URL | SMTP_PASSWORD | TELEGRAM_BOT_TOKEN | BACKUP_S3_ACCESS_KEY | BACKUP_S3_SECRET_KEY) value=$secret ;;
    *) value= ;;
  esac
  echo "$name=$value" >> "$work/build-time.env"
  echo "ARG $name" >> "$work/args"
  build_args+=(--build-arg "$name")
done
sed -i -e "/^[[:space:]]*FROM/r $work/args" "$work"/deploy/docker/*.Dockerfile

# `exclude_from_hc` is a Coolify-only key that plain compose rejects.
sed -i '/exclude_from_hc:/d' "$compose"

# The variables come from the env file only, as in Coolify.
env -u DATABASE_URL -u APP_URL docker compose --env-file "$work/build-time.env" --project-name coolify-build-test \
  --project-directory "$work" --file "$compose" build "${build_args[@]}" "${services[@]}"

for service in "${services[@]}"; do
  image=coolify-build-test-$service
  metadata=$(docker image history --no-trunc "$image" && docker image inspect "$image")
  if [[ $metadata == *"$secret"* ]]; then
    echo "::error::the $service image contains the value of a secret (see the note on \`from\` in its Dockerfile)"
    exit 1
  fi
  echo "$service: built, no secret in the image"
done
