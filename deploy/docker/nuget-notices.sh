#!/usr/bin/env bash
# Write the third-party notices of a published .NET app: name, copyright and license of every NuGet
# package in its *.deps.json, the notice files the packages ship, and the license texts.
# Used by api.Dockerfile and worker.Dockerfile (build stage).
#
#   nuget-notices.sh <publish-dir> <license-texts-dir> > THIRD-PARTY-NOTICES.txt
#
# Fails on a license without a text in <license-texts-dir>: check that it allows closed distribution
# (no GPL/AGPL), then add its SPDX text there as <SPDX-id>.txt. A package that ships a license file instead of
# an SPDX id needs a copy of that file as packages/<package id>.txt, so a changed license fails here too.
set -euo pipefail

publish_dir="$1"
texts_dir="$2"
packages_dir="${NUGET_PACKAGES:-$HOME/.nuget/packages}"

# First value of an XML element of a nuspec.
field() { sed -nE "s:.*<$1( [^>]*)?>([^<]*)</$1>.*:\2:p" "$2" | head -n 1; }

deps=("$publish_dir"/*.deps.json)
[ -f "${deps[0]}" ] || { echo "No *.deps.json in $publish_dir" >&2; exit 1; }
# Only packages have a "path" (<id>/<version>, lower case); project references do not.
mapfile -t packages < <(sed -nE 's/^ *"path": "([^"]+)".*/\1/p' "${deps[@]}" | sort -u)
[ "${#packages[@]}" -gt 0 ] || { echo "No packages found in ${deps[*]}" >&2; exit 1; }

echo "This software includes the following third-party packages. Each remains under its own license."
used=()
for package in "${packages[@]}"; do
  dir="$packages_dir/$package"
  nuspec="$(find "$dir" -maxdepth 1 -iname '*.nuspec' -print -quit)"
  [ -n "$nuspec" ] || { echo "No nuspec for $package in $dir" >&2; exit 1; }
  license="$(field license "$nuspec")"
  if grep -q '<license type="file">' "$nuspec"; then
    reviewed="$texts_dir/packages/${package%%/*}.txt"
    if ! cmp -s "$dir/$license" "$reviewed"; then
      echo "$package: its license file '$license' differs from $reviewed or that is missing (see the header of $0)" >&2
      exit 1
    fi
    license="see $license below" # printed with the files the package ships
  elif [ -z "$license" ] || [ ! -f "$texts_dir/$license.txt" ]; then
    echo "$package: license '$license' has no text in $texts_dir (see the header of $0)" >&2
    exit 1
  else
    used+=("$license")
  fi

  copyright="$(field copyright "$nuspec")"
  url="$(field projectUrl "$nuspec")"
  printf '\n%s\n%s %s\nLicense: %s\n' "$(printf '=%.0s' {1..80})" "$(field id "$nuspec")" "$(field version "$nuspec")" "$license"
  echo "Copyright: ${copyright:-$(field authors "$nuspec")}"
  [ -z "$url" ] || echo "Project: $url"
  while IFS= read -r file; do
    printf '\n--- %s ---\n' "$(basename "$file")"
    cat "$file"
    echo
  done < <(find "$dir" -maxdepth 1 -type f \( -iname 'license*' -o -iname 'notice*' -o -iname 'third-party*' -o -iname 'thirdparty*' \) | sort)
done

while IFS= read -r license; do
  printf '\n%s\nLicense text: %s\n\n' "$(printf '=%.0s' {1..80})" "$license"
  cat "$texts_dir/$license.txt"
done < <(printf '%s\n' "${used[@]}" | sort -u)
