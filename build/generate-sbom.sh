#!/usr/bin/env bash
set -Eeuo pipefail

if (( $# != 5 )); then
    echo "Usage: generate-sbom.sh <assets> <output> <version> <commit> <runtime>" >&2
    exit 2
fi

assets_file="$1"
output_file="$2"
version="$3"
source_revision="$4"
runtime_identifier="$5"

if [[ ! -r "${assets_file}" ]]; then
    echo "NuGet assets file is missing: ${assets_file}" >&2
    exit 1
fi

jq \
    --arg version "${version}" \
    --arg commit "${source_revision}" \
    --arg runtime "${runtime_identifier}" \
    '
    {
      bomFormat: "CycloneDX",
      specVersion: "1.6",
      version: 1,
      metadata: {
        component: {
          type: "application",
          name: "GarnetService",
          version: $version,
          properties: [
            { name: "source:commit", value: $commit },
            { name: "build:runtime-identifier", value: $runtime }
          ]
        }
      },
      components: [
        .libraries
        | to_entries[]
        | select(.value.type == "package")
        | (.key | split("/")) as $package
        | {
            type: "library",
            "bom-ref": ("pkg:nuget/" + $package[0] + "@" + $package[1]),
            name: $package[0],
            version: $package[1],
            purl: ("pkg:nuget/" + $package[0] + "@" + $package[1])
          }
      ] | sort_by(.name, .version)
    }
    ' "${assets_file}" >"${output_file}"

jq -e '
    .bomFormat == "CycloneDX" and
    .specVersion == "1.6" and
    (.components | length) > 0
' "${output_file}" >/dev/null

echo "CycloneDX SBOM created at ${output_file}."
