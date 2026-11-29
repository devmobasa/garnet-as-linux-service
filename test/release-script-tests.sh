#!/usr/bin/env bash
set -Eeuo pipefail

repository_root="$(cd -- "$(dirname -- "${BASH_SOURCE[0]}")/.." && pwd)"
test_directory="$(mktemp -d)"
trap 'rm -rf -- "${test_directory}"' EXIT

if "${repository_root}/build/release.sh" unsupported-runtime >/dev/null 2>&1; then
    echo "Release script accepted an unsupported runtime." >&2
    exit 1
fi

if "${repository_root}/build/release.sh" linux-x64 / >/dev/null 2>&1; then
    echo "Release script accepted a destructive output directory." >&2
    exit 1
fi

if "${repository_root}/build/release.sh" \
    linux-x64 \
    "${repository_root}/unrelated-output" >/dev/null 2>&1
then
    echo "Release script accepted output outside artifacts/publish." >&2
    exit 1
fi

if GARNET_SERVICE_VERSION=not-a-version \
    "${repository_root}/build/release.sh" linux-x64 >/dev/null 2>&1
then
    echo "Release script accepted an invalid application version." >&2
    exit 1
fi

mkdir -p \
    "${test_directory}/external-publish/publish/linux-x64" \
    "${test_directory}/repo/build"
cp -- \
    "${repository_root}/build/release.sh" \
    "${test_directory}/repo/build/release.sh"
ln -s -- \
    "${test_directory}/external-publish" \
    "${test_directory}/repo/artifacts"
touch "${test_directory}/external-publish/publish/linux-x64/sentinel"
symlink_error="${test_directory}/symlink-error"

if bash "${test_directory}/repo/build/release.sh" linux-x64 \
    >/dev/null 2>"${symlink_error}"
then
    echo "Release script accepted a symbolic-link publish root." >&2
    exit 1
fi

if ! grep -q \
    "Refusing to publish through a symbolic link outside the repository." \
    "${symlink_error}"
then
    echo "Release script did not reject the symbolic-link publish root." >&2
    exit 1
fi

if [[ ! -f \
    "${test_directory}/external-publish/publish/linux-x64/sentinel" ]]
then
    echo "Release script deleted content through a symbolic-link publish root." >&2
    exit 1
fi

echo "Release-script guard tests passed."
