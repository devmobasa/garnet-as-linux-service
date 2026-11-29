#!/usr/bin/env bash
set -Eeuo pipefail

repository_root="$(cd -- "$(dirname -- "${BASH_SOURCE[0]}")/../.." && pwd)"
test_directory="$(mktemp -d)"
trap 'rm -rf -- "${test_directory}"' EXIT

# shellcheck source=deploy/environment-file.sh
source "${repository_root}/deploy/environment-file.sh"

environment_file="${test_directory}/garnet.env"
printf '%s\n' \
    '# comment' \
    '  garnet__hostaddress = "127.0.0.1"  ' \
    "GARNET__PORT='6380'" \
    >"${environment_file}"

host="$(read_systemd_environment_value \
    "${environment_file}" \
    Garnet__HostAddress)"
port="$(read_systemd_environment_value \
    "${environment_file}" \
    Garnet__Port)"

[[ "${host}" == "127.0.0.1" ]]
[[ "${port}" == "6380" ]]

assert_memory_value()
{
    local expected="$1"
    shift
    local actual

    printf '%s\n' "$@" >"${environment_file}"
    actual="$(read_systemd_environment_value "${environment_file}" Garnet__MemorySize)"
    if [[ "${actual}" != "${expected}" ]]; then
        printf 'Expected memory size %q, got %q.\n' "${expected}" "${actual}" >&2
        exit 1
    fi
}

assert_memory_value 512m 'Garnet__MemorySize=512m'
assert_memory_value 512m $' \tGarnet__MemorySize = "512m" \t\r'
assert_memory_value 512M "GARNET__MEMORYSIZE='512M'"
assert_memory_value 512m "Garnet__MemorySize=5\\12\\" 'm'
assert_memory_value 512m "Garnet__MemorySize=\"512\\" 'm"'
assert_memory_value '5\12m' 'Garnet__MemorySize="5\12m"'
assert_memory_value $'512\nm' "Garnet__MemorySize='512" "m'"
assert_memory_value $'512\\\rm' $'Garnet__MemorySize="512\\\rm"'
assert_memory_value 256m 'OTHER="first line' 'Garnet__MemorySize=512m' '"' \
    'Garnet__MemorySize=256m'

printf '%s' $'# comment\\\rGARNET__PASSWORD=""\rGarnet__PasswordFile=/ignored' \
    >"${environment_file}"
for key in Garnet__Password Garnet__PasswordFile; do
    [[ "$(read_systemd_environment_value "${environment_file}" "${key}" presence)" == present ]]
done

printf '%s' $'OTHER="first line\rGarnet__Password=ignored"\r; Garnet__PasswordFile=ignored' \
    >"${environment_file}"
for key in Garnet__Password Garnet__PasswordFile; do
    [[ -z "$(read_systemd_environment_value "${environment_file}" "${key}" presence)" ]]
done

printf '%s\n' \
    'Garnet__Port=6379' \
    'garnet__port=6380' \
    >"${environment_file}"

if read_systemd_environment_value \
    "${environment_file}" \
    Garnet__Port >/dev/null 2>&1
then
    echo "Duplicate case-insensitive environment keys were accepted." >&2
    exit 1
fi

echo "Environment-file tests passed."
