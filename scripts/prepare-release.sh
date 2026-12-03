#!/usr/bin/env bash
set -euo pipefail

check_only=false
if [[ ${1:-} == --check ]]; then
  check_only=true
  shift
fi

version=${1:-}
number='(0|[1-9][0-9]*)'
identifier='(0|[1-9][0-9]*|[0-9]*[A-Za-z-][0-9A-Za-z-]*)'
pattern="^$number\\.$number\\.$number(-$identifier(\\.$identifier)*)?$"

if [[ $# != 1 || ! "$version" =~ $pattern ]]; then
  echo "Usage: prepare-release.sh [--check] MAJOR.MINOR.PATCH[-PRERELEASE]" >&2
  exit 2
fi

project="$(dirname -- "${BASH_SOURCE[0]}")/../SteamMcp.csproj"

if "$check_only"; then
  project_version=$(dotnet msbuild "$project" -nologo -getProperty:Version)
  if [[ "$project_version" != "$version" ]]; then
    printf 'SteamMcp.csproj declares %s, but the tag requests %s. Prepare and commit the project version before tagging.\n' \
      "$project_version" "$version" >&2
    exit 1
  fi
  exit 0
fi

prefix=${version%%-*}
suffix=${version#"$prefix"}
suffix=${suffix#-}

temporary=$(mktemp "$(dirname -- "$project")/.steam-version.XXXXXX")
trap 'rm -f -- "$temporary"' EXIT

if ! awk -v prefix="$prefix" -v suffix="$suffix" '
  /^[[:space:]]*<VersionPrefix>[^<]+<\/VersionPrefix>[[:space:]]*$/ {
    indent = $0
    sub(/<VersionPrefix>.*/, "", indent)
    print indent "<VersionPrefix>" prefix "</VersionPrefix>"
    if (suffix != "") {
      print indent "<VersionSuffix>" suffix "</VersionSuffix>"
    }
    matches++
    next
  }
  /^[[:space:]]*<VersionSuffix>[^<]*<\/VersionSuffix>[[:space:]]*$/ { next }
  { print }
  END { if (matches != 1) exit 1 }
' "$project" >"$temporary"; then
  echo "Expected exactly one VersionPrefix in SteamMcp.csproj." >&2
  exit 1
fi

if ! cmp -s "$project" "$temporary"; then
  chmod --reference="$project" "$temporary"
  mv -- "$temporary" "$project"
fi

printf 'SteamMcp.csproj release version: %s\n' "$version"
