#!/usr/bin/env bash
set -Eeuo pipefail

repository_root="$(cd -- "$(dirname -- "${BASH_SOURCE[0]}")/../.." && pwd)"
test_directory="$(mktemp -d)"
trap 'rm -rf "${test_directory}"' EXIT

source "${repository_root}/deploy/account-ownership.sh"

mock_user_exists=true
mock_user_id=1001
mock_user_primary_group_id=1002
mock_user_group_ids="1002"
mock_group_exists=true
mock_group_id=1002
calls=()

id()
{
    if [[ "${mock_user_exists}" != true ]]; then
        return 1
    fi

    case "$1" in
        --user) printf '%s\n' "${mock_user_id}" ;;
        --group) printf '%s\n' "${mock_user_primary_group_id}" ;;
        --groups) printf '%s\n' "${mock_user_group_ids}" ;;
        *) return 2 ;;
    esac
}

getent()
{
    if [[ "${mock_group_exists}" == true ]]; then
        printf 'garnet:x:%s:\n' "${mock_group_id}"
        return
    fi

    return 2
}

userdel()
{
    calls+=("userdel:$1")
}

groupdel()
{
    calls+=("groupdel:$1")
}

assert_no_calls()
{
    if (( ${#calls[@]} != 0 )); then
        echo "Expected no identity deletion, got: ${calls[*]}" >&2
        exit 1
    fi
}

user_marker="${test_directory}/user-marker"
group_marker="${test_directory}/group-marker"
ownership_marker="${test_directory}/ownership-marker"

if require_installer_owned_identity \
    "${ownership_marker}" "${mock_user_id}" "user garnet"
then
    echo "An identity without an ownership marker was accepted." >&2
    exit 1
fi

printf '%s\n' "${mock_user_id}" >"${ownership_marker}"
require_installer_owned_identity \
    "${ownership_marker}" "${mock_user_id}" "user garnet"

if require_installer_owned_identity \
    "${ownership_marker}" 9999 "user garnet"
then
    echo "An identity with a mismatched ownership marker was accepted." >&2
    exit 1
fi

ensure_isolated_service_user garnet "${mock_group_id}"
mock_user_primary_group_id=9999
if ensure_isolated_service_user garnet "${mock_group_id}"; then
    echo "A user with a different primary group was accepted." >&2
    exit 1
fi
mock_user_primary_group_id="${mock_group_id}"

mock_user_group_ids="${mock_group_id} 9999"
if ensure_isolated_service_user garnet "${mock_group_id}"; then
    echo "A user with supplementary groups was accepted." >&2
    exit 1
fi
mock_user_group_ids="${mock_group_id}"

remove_installer_created_user garnet "${user_marker}"
assert_no_calls

printf '%s\n' "${mock_user_id}" >"${user_marker}"
remove_installer_created_user garnet "${user_marker}"
[[ "${calls[*]}" == "userdel:garnet" ]]
[[ ! -e "${user_marker}" ]]

calls=()
printf '%s\n' 9999 >"${user_marker}"
remove_installer_created_user garnet "${user_marker}"
assert_no_calls
[[ ! -e "${user_marker}" ]]

remove_installer_created_group garnet "${group_marker}"
assert_no_calls

printf '%s\n' "${mock_group_id}" >"${group_marker}"
remove_installer_created_group garnet "${group_marker}"
[[ "${calls[*]}" == "groupdel:garnet" ]]
[[ ! -e "${group_marker}" ]]

calls=()
printf '%s\n' 9999 >"${group_marker}"
remove_installer_created_group garnet "${group_marker}"
assert_no_calls
[[ ! -e "${group_marker}" ]]

echo "Account ownership tests passed."
