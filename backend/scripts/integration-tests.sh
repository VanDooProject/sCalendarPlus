#!/usr/bin/env bash
# Runs one part of the integration tests: `integration-tests.sh <part> [dotnet test options]`, part 1 to 3.
# CI runs the parts as parallel jobs, because the whole suite takes about 20 minutes on one runner.
# The last part takes every namespace the other parts do not name, so a new folder is never left out.
set -euo pipefail

parts=(
  'Auth Billing Bookings Calendars'
  'CalDav Events Feeds Groups'
)
last=$((${#parts[@]} + 1))

part="${1:-}"
if ! [[ "$part" =~ ^[0-9]+$ ]] || ((part < 1 || part > last)); then
  echo "usage: $0 <1-$last> [dotnet test options]" >&2
  exit 2
fi
shift

if ((part == last)); then
  option=--filter-not-namespace
  names="${parts[*]}"
else
  option=--filter-namespace
  names="${parts[part - 1]}"
fi

filters=()
for name in $names; do
  filters+=("$option" "SCalenderPlus.IntegrationTests.$name")
done

cd "$(dirname "$0")/.."
dotnet test --project tests/SCalenderPlus.IntegrationTests "$@" "${filters[@]}"
