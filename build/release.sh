#!/usr/bin/env bash
set -Eeuo pipefail

repository_root="$(realpath -e -- "$(dirname -- "${BASH_SOURCE[0]}")/..")"
expected_publish_root="${repository_root}/artifacts/publish"
publish_root="$(realpath -m -- "${expected_publish_root}")"
runtime_identifier="${1:-linux-x64}"
output_directory="${publish_root}/${runtime_identifier}"
version="${GARNET_SERVICE_VERSION:-0.1.0}"

if (( $# > 1 )); then
    echo "Usage: ./build/release.sh [linux-x64|linux-arm64]" >&2
    exit 2
fi

case "${runtime_identifier}" in
    linux-x64|linux-arm64) ;;
    *)
        echo "Unsupported runtime identifier: ${runtime_identifier}" >&2
        echo "Supported values: linux-x64, linux-arm64" >&2
        exit 2
        ;;
esac

if [[ -L "${repository_root}/artifacts" ]] ||
    [[ -L "${repository_root}/artifacts/publish" ]] ||
    [[ "${publish_root}" != "${expected_publish_root}" ]]
then
    echo "Refusing to publish through a symbolic link outside the repository." >&2
    exit 2
fi

if [[ "${output_directory}" != \
    "${publish_root}/linux-x64" && \
    "${output_directory}" != \
    "${publish_root}/linux-arm64" ]]
then
    echo "Refusing to remove unexpected output path: ${output_directory}" >&2
    exit 2
fi

if [[ -L "${output_directory}" ]]; then
    echo "Refusing to replace a symbolic-link output directory." >&2
    exit 2
fi

if [[ ! "${version}" =~ ^[0-9]+\.[0-9]+\.[0-9]+(-[0-9A-Za-z.-]+)?(\+[0-9A-Za-z.-]+)?$ ]]; then
    echo "GARNET_SERVICE_VERSION must be a semantic version." >&2
    exit 2
fi

source_revision="$(git -C "${repository_root}" rev-parse --verify HEAD 2>/dev/null || printf unknown)"
if [[ -n "$(git -C "${repository_root}" status --short 2>/dev/null)" ]]; then
    source_revision="${source_revision}-dirty"
fi

rm -rf -- "${output_directory}"
mkdir -p -- "${output_directory}"

dotnet restore \
    "${repository_root}/src/GarnetService/GarnetService.csproj" \
    --locked-mode
dotnet publish \
    "${repository_root}/src/GarnetService/GarnetService.csproj" \
    --configuration Release \
    --runtime "${runtime_identifier}" \
    --self-contained true \
    --no-restore \
    --output "${output_directory}" \
    -p:Version="${version}" \
    -p:SourceRevisionId="${source_revision}" \
    -p:ContinuousIntegrationBuild=true

cp -- "${repository_root}/LICENSE" "${output_directory}/LICENSE"
cp -R -- "${repository_root}/licenses/." "${output_directory}/licenses/"

assets_file="${repository_root}/src/GarnetService/obj/project.assets.json"
package_folders="$(jq -r '.packageFolders | keys[]' "${assets_file}")"
# NuGet normally leaves package-root notice files out of the publish directory.
package_notices="$(jq -r --arg rid "${runtime_identifier}" '
    . as $assets
    | .targets | to_entries[] | select(.key | endswith("/" + $rid)) | .value
    | to_entries[] | select(.value.runtime or .value.native or .value.runtimeTargets)
    | $assets.libraries[.key] | select(.type == "package")
    | .path as $package | .files[]
    | select(test("^(license|notices?|third-party-notices)(\\.[^/]+)?$"; "i"))
    | "\($package)/\(.)"
' "${assets_file}")"
while IFS= read -r notice; do
    [[ -n "${notice}" ]] || continue
    notice_source=""
    while IFS= read -r package_folder; do
        if [[ -f "${package_folder}/${notice}" ]]; then
            notice_source="${package_folder}/${notice}"
            break
        fi
    done <<<"${package_folders}"
    if [[ -z "${notice_source}" ]]; then
        echo "Dependency notice is missing from the restored packages: ${notice}" >&2
        exit 1
    fi
    install -D -m 0644 -- "${notice_source}" "${output_directory}/licenses/nuget/${notice}"
done <<<"${package_notices}"

chmod +x \
    "${output_directory}/GarnetService" \
    "${output_directory}/account-ownership.sh" \
    "${output_directory}/install.sh" \
    "${output_directory}/start.sh" \
    "${output_directory}/uninstall.sh"

"${repository_root}/build/generate-sbom.sh" \
    "${assets_file}" \
    "${output_directory}/sbom.cdx.json" \
    "${version}" \
    "${source_revision}" \
    "${runtime_identifier}"

checksum_file="$(mktemp)"
if ! (
    cd -- "${output_directory}"
    find . -type f ! -name SHA256SUMS -print0 |
        sort -z |
        xargs -0 sha256sum
) >"${checksum_file}"
then
    rm -f -- "${checksum_file}"
    exit 1
fi
mv -- "${checksum_file}" "${output_directory}/SHA256SUMS"
(
    cd -- "${output_directory}"
    sha256sum --check --strict --quiet SHA256SUMS
)

host_runtime=""
case "$(uname -m)" in
    x86_64) host_runtime="linux-x64" ;;
    aarch64|arm64) host_runtime="linux-arm64" ;;
esac

if [[ "${runtime_identifier}" == "${host_runtime}" ]]; then
    bundle_directory="$(mktemp -d)"
    trap 'rm -rf -- "${bundle_directory}"' EXIT
    DOTNET_BUNDLE_EXTRACT_BASE_DIR="${bundle_directory}" \
        "${output_directory}/GarnetService" --version
else
    file "${output_directory}/GarnetService"
fi
echo "Release created at ${output_directory}"
