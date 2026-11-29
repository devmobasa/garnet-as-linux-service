#!/usr/bin/env bash
set -Eeuo pipefail

if (( $# != 1 )); then
    echo "Usage: ./test/published-binary-tests.sh <release-directory>" >&2
    exit 2
fi

release_directory="$(realpath -- "$1")"
binary="${release_directory}/GarnetService"
test_directory="$(mktemp -d)"
password_file="${test_directory}/password"
wrong_password_file="${test_directory}/wrong-password"
log_file="${test_directory}/service.log"
service_pid=""

cleanup()
{
    if [[ -n "${service_pid}" ]] && kill -0 "${service_pid}" 2>/dev/null; then
        kill -TERM "${service_pid}" 2>/dev/null || true
        wait "${service_pid}" 2>/dev/null || true
    fi
    rm -rf -- "${test_directory}"
}
trap cleanup EXIT

export DOTNET_BUNDLE_EXTRACT_BASE_DIR="${test_directory}/bundle"

if [[ ! -x "${binary}" ]]; then
    echo "Published GarnetService is missing or not executable." >&2
    exit 1
fi

(
    cd -- "${release_directory}"
    sha256sum --check --strict --quiet SHA256SUMS
    for notice in LICENSE licenses/garnet/LICENSE licenses/garnet/NOTICE.md \
        licenses/dotnet-runtime/LICENSE.TXT licenses/dotnet-runtime/THIRD-PARTY-NOTICES.TXT
    do
        if [[ ! -s "${notice}" ]] ||
            ! grep -Fxq "$(sha256sum -- "./${notice}")" SHA256SUMS
        then
            echo "Published release is missing a checksummed license or notice: ${notice}" >&2
            exit 1
        fi
    done
    ./install.sh --verify-only >/dev/null
)

version_output="$("${binary}" --version)"
if [[ "${version_output}" != GarnetService\ * || "${version_output}" == *$'\n'* ]]; then
    echo "Published binary did not report a single-line version." >&2
    exit 1
fi

if ! jq -e '
    .bomFormat == "CycloneDX" and
    .specVersion == "1.6" and
    (.components | length) > 0
' "${release_directory}/sbom.cdx.json" >/dev/null
then
    echo "Published release does not contain a valid CycloneDX SBOM." >&2
    exit 1
fi

check_service()
{
    local host="$1"
    local port="$2"
    local healthy=false

    for _ in {1..50}; do
        if "${binary}" health-check \
            --host "${host}" \
            --port "${port}" \
            --password-file "${password_file}" >/dev/null 2>&1
        then
            healthy=true
            break
        fi

        if ! kill -0 "${service_pid}" 2>/dev/null; then
            break
        fi
        sleep 0.1
    done

    if [[ "${healthy}" != true ]]; then
        echo "Published binary did not become healthy on ${host}." >&2
        sed -n '1,240p' "${log_file}" >&2
        exit 1
    fi

    if "${binary}" health-check \
        --host "${host}" \
        --port "${port}" \
        --password-file "${wrong_password_file}" >/dev/null 2>&1
    then
        echo "Health check accepted an incorrect password." >&2
        exit 1
    fi

    kill -TERM "${service_pid}"
    wait "${service_pid}"
    service_pid=""

    if rg -F "$(tr -d '\n' <"${password_file}")" "${log_file}" >/dev/null; then
        echo "Published binary logged its password." >&2
        exit 1
    fi
}

available_port()
{
    python3 - "$1" <<'PY'
import socket
import sys
with socket.socket() as listener:
    listener.bind((sys.argv[1], 0))
    print(listener.getsockname()[1])
PY
}

printf '%064d\n' 0 >"${password_file}"
printf '%064d\n' 1 >"${wrong_password_file}"

port="$(available_port 127.0.0.1)"
env \
    DOTNET_ENVIRONMENT=Production \
    Garnet__HostAddress=127.0.0.1 \
    Garnet__Port="${port}" \
    Garnet__PasswordFile="${password_file}" \
    Garnet__EnableAof=false \
    Garnet__Recover=false \
    "${binary}" >"${log_file}" 2>&1 &
service_pid=$!
check_service 127.0.0.1 "${port}"

port="$(available_port 127.0.0.2)"
env \
    DOTNET_ENVIRONMENT=Production \
    Garnet__HostAddress=127.0.0.2 \
    Garnet__Port="${port}" \
    Garnet__Password="$(<"${wrong_password_file}")" \
    Garnet__PasswordFile="${wrong_password_file}" \
    CREDENTIALS_DIRECTORY="${test_directory}/ignored" \
    Garnet__EnableAof=false \
    Garnet__Recover=false \
    "${binary}" --systemd-credential "${password_file}" >"${log_file}" 2>&1 &
service_pid=$!
check_service 127.0.0.2 "${port}"

echo "Published binary tests passed for ${version_output}."
