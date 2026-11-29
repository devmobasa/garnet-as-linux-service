#!/usr/bin/env bash

record_created_identity()
{
    local marker_file="$1"
    local identifier="$2"

    install -o root -g root -m 0600 /dev/null "${marker_file}"
    printf '%s\n' "${identifier}" >"${marker_file}"
}

require_installer_owned_identity()
{
    local marker_file="$1"
    local current_identifier="$2"
    local identity_name="$3"

    if [[ ! -f "${marker_file}" ]]; then
        echo "Refusing to use pre-existing ${identity_name} without an installer ownership record." >&2
        return 1
    fi

    if [[ "$(<"${marker_file}")" != "${current_identifier}" ]]; then
        echo "Refusing to use ${identity_name}: its ID does not match the installer ownership record." >&2
        return 1
    fi
}

ensure_isolated_service_user()
{
    local user_name="$1"
    local expected_group_id="$2"
    local primary_group_id
    local group_id

    primary_group_id="$(id --group "${user_name}")"
    if [[ "${primary_group_id}" != "${expected_group_id}" ]]; then
        echo "Refusing to use user ${user_name}: its primary group is not the installer-owned service group." >&2
        return 1
    fi

    for group_id in $(id --groups "${user_name}"); do
        if [[ "${group_id}" != "${expected_group_id}" ]]; then
            echo "Refusing to use user ${user_name}: supplementary group ${group_id} would grant the service unrelated privileges." >&2
            return 1
        fi
    done
}

get_group_id()
{
    local group_name="$1"
    local group_entry
    local group_id

    group_entry="$(getent group "${group_name}")" || return 1
    IFS=: read -r _ _ group_id _ <<<"${group_entry}"
    printf '%s\n' "${group_id}"
}

remove_installer_created_user()
{
    local user_name="$1"
    local marker_file="$2"
    local current_identifier
    local recorded_identifier

    if ! current_identifier="$(id --user "${user_name}" 2>/dev/null)"; then
        rm -f "${marker_file}"
        return
    fi

    if [[ ! -f "${marker_file}" ]]; then
        echo "Preserving pre-existing user ${user_name}."
        return
    fi

    recorded_identifier="$(<"${marker_file}")"
    if [[ "${current_identifier}" != "${recorded_identifier}" ]]; then
        echo "Preserving user ${user_name}: its UID no longer matches the installer record." >&2
        rm -f "${marker_file}"
        return
    fi

    userdel "${user_name}"
    rm -f "${marker_file}"
}

remove_installer_created_group()
{
    local group_name="$1"
    local marker_file="$2"
    local current_identifier
    local recorded_identifier

    if ! current_identifier="$(get_group_id "${group_name}")"; then
        rm -f "${marker_file}"
        return
    fi

    if [[ ! -f "${marker_file}" ]]; then
        echo "Preserving pre-existing group ${group_name}."
        return
    fi

    recorded_identifier="$(<"${marker_file}")"
    if [[ "${current_identifier}" != "${recorded_identifier}" ]]; then
        echo "Preserving group ${group_name}: its GID no longer matches the installer record." >&2
        rm -f "${marker_file}"
        return
    fi

    groupdel "${group_name}"
    rm -f "${marker_file}"
}
