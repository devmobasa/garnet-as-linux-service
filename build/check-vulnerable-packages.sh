#!/usr/bin/env bash
set -Eeuo pipefail

repository_root="$(cd -- "$(dirname -- "${BASH_SOURCE[0]}")/.." && pwd)"
report="$(mktemp)"
trap 'rm -f -- "${report}"' EXIT

dotnet list "${repository_root}/GarnetService.slnx" package \
    --vulnerable \
    --include-transitive \
    --format json >"${report}"

vulnerability_count="$(jq '
    [
      .projects[]?.frameworks[]? |
      ((.topLevelPackages // []) + (.transitivePackages // []))[]? |
      select(((.vulnerabilities // []) | length) > 0)
    ] | length
' "${report}")"

if (( vulnerability_count > 0 )); then
    jq '.' "${report}" >&2
    echo "NuGet reported ${vulnerability_count} vulnerable package entries." >&2
    exit 1
fi

echo "NuGet reported no known vulnerable dependencies."
