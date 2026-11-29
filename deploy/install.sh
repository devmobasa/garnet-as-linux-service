#!/usr/bin/env bash
set -Eeuo pipefail

service_name="garnet.service"
service_user="garnet"
service_group="garnet"
install_directory="/opt/garnet"
release_root="${install_directory}/releases"
current_link="${install_directory}/current"
config_directory="/etc/garnet"
unit_directory="/etc/systemd/system"
unit_path="${unit_directory}/${service_name}"
script_directory="$(cd -- "$(dirname -- "${BASH_SOURCE[0]}")" && pwd)"
created_user_marker="${config_directory}/.installer-created-user"
created_group_marker="${config_directory}/.installer-created-group"
ownership_helper="${script_directory}/account-ownership.sh"
environment_file_helper="${script_directory}/environment-file.sh"
incoming_directory=""
previous_target=""
switched_current=false
unit_backup_directory=""
unit_changed=false
previous_unit_present=false
previous_service_enabled=false
previous_service_active=false
verify_only=false
health_host=127.0.0.1
health_port_number=6379

if [[ "${1:-}" == "--verify-only" ]]; then
    verify_only=true
elif (( $# > 0 )); then
    echo "Usage: sudo ./install.sh [--verify-only]" >&2
    exit 2
fi

switch_current()
{
    local target="$1"
    local temporary_link="${install_directory}/.current.$$"

    rm -f -- "${temporary_link}"
    ln -s -- "${target}" "${temporary_link}"
    mv -Tf -- "${temporary_link}" "${current_link}"
}

run_health_check()
{
    "${current_link}/GarnetService" health-check \
        --host "${health_host}" \
        --port "${health_port_number}" \
        --password-file "${config_directory}/password"
}

cleanup()
{
    if [[ -n "${incoming_directory}" ]]; then
        rm -rf -- "${incoming_directory}"
    fi
    if [[ -n "${unit_backup_directory}" ]]; then
        rm -rf -- "${unit_backup_directory}"
    fi
}

rollback()
{
    local exit_code="$1"
    local rollback_failed=false
    local previous_release_ready=true
    trap - ERR
    trap '' HUP INT TERM

    if [[ "${switched_current}" == true && -z "${previous_target}" ]]; then
        if ! systemctl disable --now "${service_name}" 2>/dev/null; then
            rollback_failed=true
        fi
        if ! rm -f -- "${current_link}"; then
            rollback_failed=true
        fi
    elif [[ "${switched_current}" == true ]]; then
        echo "New Garnet release failed verification; restoring the previous release." >&2
        if ! switch_current "${previous_target}"; then
            rollback_failed=true
            previous_release_ready=false
        fi
    fi

    if [[ "${unit_changed}" == true ]]; then
        if [[ "${previous_unit_present}" == true ]]; then
            if ! rm -f -- "${unit_path}" ||
                ! cp -a -- \
                    "${unit_backup_directory}/${service_name}" \
                    "${unit_path}"
            then
                rollback_failed=true
                previous_release_ready=false
            fi
        elif ! rm -f -- "${unit_path}"; then
            rollback_failed=true
            previous_release_ready=false
        fi

        if ! systemctl daemon-reload; then
            rollback_failed=true
            previous_release_ready=false
        fi

        if [[ "${previous_unit_present}" == true ]]; then
            if [[ "${previous_service_enabled}" == true ]]; then
                if ! systemctl enable "${service_name}" >/dev/null 2>&1; then
                    rollback_failed=true
                    previous_release_ready=false
                fi
            elif ! systemctl disable "${service_name}" >/dev/null 2>&1; then
                rollback_failed=true
                previous_release_ready=false
            fi
        fi
    fi

    if [[ "${switched_current}" == true || "${unit_changed}" == true ]]; then
        systemctl reset-failed "${service_name}" 2>/dev/null || true
    fi

    if [[ "${switched_current}" == true && -n "${previous_target}" ]]; then
        if [[ "${previous_unit_present}" != true ]]; then
            rollback_failed=true
            previous_release_ready=false
        fi

        if [[ "${previous_release_ready}" == true ]]; then
            if [[ "${previous_service_active}" == true ]]; then
                if ! systemctl restart "${service_name}"; then
                    rollback_failed=true
                elif ! run_health_check; then
                    rollback_failed=true
                fi
            elif ! systemctl stop "${service_name}"; then
                rollback_failed=true
            fi
        fi

        if [[ "${rollback_failed}" == true ]]; then
            echo "Rollback failed: the previous Garnet release is not healthy." >&2
        elif [[ "${previous_service_active}" == true ]]; then
            echo "Previous Garnet release and systemd unit restored and verified." >&2
        else
            echo "Previous Garnet release and systemd unit restored to their inactive state." >&2
        fi
    fi

    exit "${exit_code}"
}

handle_interruption()
{
    local signal_name="$1"
    local exit_code="$2"

    echo "Installation interrupted by ${signal_name}; rolling back." >&2
    rollback "${exit_code}"
}

trap cleanup EXIT
trap 'rollback $?' ERR
trap 'handle_interruption SIGHUP 129' HUP
trap 'handle_interruption SIGINT 130' INT
trap 'handle_interruption SIGTERM 143' TERM

for required_file in \
    GarnetService \
    SHA256SUMS \
    account-ownership.sh \
    appsettings.json \
    environment-file.sh \
    garnet.service
do
    if [[ ! -f "${script_directory}/${required_file}" ]]; then
        echo "Missing ${required_file}. Run this script from a release directory." >&2
        exit 1
    fi
done

if [[ ! -x "${script_directory}/GarnetService" ]]; then
    echo "GarnetService is not executable." >&2
    exit 1
fi

if [[ ! -r "${ownership_helper}" ]]; then
    echo "Missing account-ownership.sh. Run this script from a release directory." >&2
    exit 1
fi

if [[ ! -r "${environment_file_helper}" ]]; then
    echo "Missing environment-file.sh. Run this script from a release directory." >&2
    exit 1
fi

(
    cd -- "${script_directory}"
    sha256sum --check --strict --quiet SHA256SUMS
)

version_output="$("${script_directory}/GarnetService" --version)"
if [[ "${version_output}" != GarnetService\ * ]]; then
    echo "Unable to determine the GarnetService release version." >&2
    exit 1
fi

release_version="${version_output#GarnetService }"

if [[ "${verify_only}" == true ]]; then
    echo "Verified GarnetService ${release_version} release checksums."
    exit 0
fi

if (( EUID != 0 )); then
    echo "This installer must run as root. Use: sudo ./install.sh" >&2
    exit 1
fi

safe_version="${release_version//[^[:alnum:]._-]/_}"
binary_checksum="$(sha256sum "${script_directory}/GarnetService")"
binary_checksum="${binary_checksum%% *}"
release_id="${safe_version}-${binary_checksum:0:12}"
release_directory="${release_root}/${release_id}"
incoming_directory="${release_root}/.${release_id}.incoming.$$"

# shellcheck source=deploy/account-ownership.sh
source "${ownership_helper}"
# shellcheck source=deploy/environment-file.sh
source "${environment_file_helper}"

install -d -o root -g root -m 0755 \
    "${config_directory}" \
    "${install_directory}" \
    "${release_root}"

if getent group "${service_group}" >/dev/null; then
    require_installer_owned_identity \
        "${created_group_marker}" \
        "$(get_group_id "${service_group}")" \
        "group ${service_group}"
else
    groupadd --system "${service_group}"
    record_created_identity \
        "${created_group_marker}" \
        "$(get_group_id "${service_group}")"
fi

if id --user "${service_user}" >/dev/null 2>&1; then
    require_installer_owned_identity \
        "${created_user_marker}" \
        "$(id --user "${service_user}")" \
        "user ${service_user}"
else
    useradd \
        --system \
        --gid "${service_group}" \
        --home-dir /var/lib/garnet \
        --shell /usr/sbin/nologin \
        --no-create-home \
        "${service_user}"
    record_created_identity \
        "${created_user_marker}" \
        "$(id --user "${service_user}")"
fi

ensure_isolated_service_user \
    "${service_user}" \
    "$(get_group_id "${service_group}")"

if [[ -L "${current_link}" ]]; then
    previous_target="$(readlink -- "${current_link}")"
elif [[ -e "${current_link}" ]]; then
    echo "${current_link} exists but is not a symbolic link." >&2
    exit 1
elif [[ -x "${install_directory}/GarnetService" ]]; then
    echo "The unversioned /opt/garnet layout is not upgrade-compatible." >&2
    echo "Remove the unused legacy installation before installing this service." >&2
    exit 1
fi

if [[ ! -d "${release_directory}" ]]; then
    install -d -o root -g root -m 0755 "${incoming_directory}"
    install -o root -g root -m 0755 \
        "${script_directory}/GarnetService" \
        "${incoming_directory}/GarnetService"
    install -o root -g root -m 0644 \
        "${script_directory}/appsettings.json" \
        "${incoming_directory}/appsettings.json"

    installed_checksum="$(sha256sum "${incoming_directory}/GarnetService")"
    installed_checksum="${installed_checksum%% *}"
    if [[ "${installed_checksum}" != "${binary_checksum}" ]]; then
        echo "Installed GarnetService checksum does not match the release." >&2
        exit 1
    fi
    if ! cmp --silent \
        "${script_directory}/appsettings.json" \
        "${incoming_directory}/appsettings.json"
    then
        echo "Installed appsettings.json does not match the release." >&2
        exit 1
    fi

    mv -- "${incoming_directory}" "${release_directory}"
    incoming_directory=""
else
    installed_checksum="$(sha256sum "${release_directory}/GarnetService")"
    installed_checksum="${installed_checksum%% *}"
    if [[ "${installed_checksum}" != "${binary_checksum}" ]]; then
        echo "Existing immutable release ${release_id} has a different checksum." >&2
        exit 1
    fi
    if ! cmp --silent \
        "${script_directory}/appsettings.json" \
        "${release_directory}/appsettings.json"
    then
        echo "Existing immutable release ${release_id} has different settings." >&2
        exit 1
    fi
fi

if [[ ! -f "${config_directory}/garnet.env" ]]; then
    install -o root -g root -m 0644 /dev/null "${config_directory}/garnet.env"
    cat >"${config_directory}/garnet.env" <<'EOF'
Garnet__HostAddress=127.0.0.1
Garnet__Port=6379
Garnet__MemorySize=256m
Garnet__IndexMemorySize=16m
Garnet__IndexMaxMemorySize=64m
Garnet__PageSize=16m
Garnet__AofMemorySize=64m
Garnet__AofPageSize=32m
Garnet__NetworkConnectionLimit=512
Garnet__DataDirectory=/var/lib/garnet
Garnet__EnableAof=true
Garnet__Recover=true
Garnet__CommitFrequencyMs=1000
Garnet__WaitForCommit=false
EOF
fi

for password_key in Garnet__Password Garnet__PasswordFile; do
    password_key_present="$(read_systemd_environment_value \
        "${config_directory}/garnet.env" "${password_key}" presence)"
    if [[ -n "${password_key_present}" ]]; then
        echo "Systemd installations must use /etc/garnet/password via LoadCredential." >&2
        echo "Remove Garnet__Password and Garnet__PasswordFile from garnet.env." >&2
        exit 1
    fi
done

# Preserve any trailing newlines inside a quoted size for Garnet to validate.
memory_size="$(read_systemd_environment_value \
    "${config_directory}/garnet.env" Garnet__MemorySize && printf '.')"
if [[ "${memory_size}" != . ]]; then
    "${script_directory}/GarnetService" validate-install-memory-size "${memory_size%$'\n.'}"
fi

password_file="${config_directory}/password"
if [[ -e "${password_file}" || -L "${password_file}" ]]; then
    if [[ -L "${password_file}" || ! -f "${password_file}" ||
        "$(stat -c '%u:%a' -- "${password_file}")" != 0:600 ]]
    then
        echo "Refusing to use ${password_file}: expected a root-owned regular file with mode 0600 and no symbolic link." >&2
        exit 1
    fi
fi
if [[ ! -s "${password_file}" ]]; then
    install -o root -g root -m 0600 /dev/null "${password_file}"
    od -An -N32 -tx1 /dev/urandom | tr -d ' \n' >"${password_file}"
fi

health_port="$(read_systemd_environment_value \
    "${config_directory}/garnet.env" \
    Garnet__Port)"
health_port="${health_port:-6379}"
if [[ ! "${health_port}" =~ ^[0-9]+$ ]] || (( ${#health_port} > 5 )); then
    echo "Garnet__Port in ${config_directory}/garnet.env is invalid." >&2
    exit 1
fi
health_port_number=$((10#${health_port}))
if (( health_port_number < 1 || health_port_number > 65535 )); then
    echo "Garnet__Port in ${config_directory}/garnet.env is invalid." >&2
    exit 1
fi

health_host="$(read_systemd_environment_value \
    "${config_directory}/garnet.env" \
    Garnet__HostAddress)"
case "${health_host:-127.0.0.1}" in
    127.0.0.1|0.0.0.0) health_host=127.0.0.1 ;;
    ::1|::) health_host=::1 ;;
    *)
        echo "Garnet__HostAddress must include a loopback listener for installation." >&2
        exit 1
        ;;
esac

if [[ -e "${unit_path}" || -L "${unit_path}" ]]; then
    previous_unit_present=true
    unit_backup_directory="$(mktemp -d)"
    cp -a -- \
        "${unit_path}" \
        "${unit_backup_directory}/${service_name}"
fi
if systemctl is-enabled --quiet "${service_name}" 2>/dev/null; then
    previous_service_enabled=true
fi
if systemctl is-active --quiet "${service_name}" 2>/dev/null; then
    previous_service_active=true
fi

unit_changed=true
install -o root -g root -m 0644 \
    "${script_directory}/garnet.service" \
    "${unit_path}"

switched_current=true
switch_current "releases/${release_id}"

systemctl daemon-reload
systemctl enable "${service_name}"
systemctl reset-failed "${service_name}" 2>/dev/null || true
if systemctl is-active --quiet "${service_name}"; then
    systemctl restart "${service_name}"
else
    systemctl start "${service_name}"
fi

systemctl is-active --quiet "${service_name}"
run_health_check

trap - ERR HUP INT TERM
switched_current=false
unit_changed=false

echo "Garnet ${release_version} is running as ${service_name}."
echo "Current release: ${current_link} -> releases/${release_id}"
echo "Configuration: ${config_directory}/garnet.env"
echo "Password: ${config_directory}/password (root-readable only)"
echo "Logs: journalctl -u ${service_name}"
