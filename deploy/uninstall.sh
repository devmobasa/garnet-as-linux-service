#!/usr/bin/env bash
set -Eeuo pipefail

script_directory="$(cd -- "$(dirname -- "${BASH_SOURCE[0]}")" && pwd)"
config_directory="/etc/garnet"
created_user_marker="${config_directory}/.installer-created-user"
created_group_marker="${config_directory}/.installer-created-group"
ownership_helper="${script_directory}/account-ownership.sh"

purge=false
if [[ "${1:-}" == "--purge" ]]; then
    purge=true
elif (( $# > 0 )); then
    echo "Usage: sudo ./uninstall.sh [--purge]" >&2
    exit 2
fi

if (( EUID != 0 )); then
    echo "This uninstaller must run as root. Use: sudo ./uninstall.sh" >&2
    exit 1
fi

if [[ "${purge}" == true ]]; then
    if [[ ! -r "${ownership_helper}" ]]; then
        echo "Missing account-ownership.sh. Run this script from a release directory." >&2
        exit 1
    fi

    # shellcheck source=deploy/account-ownership.sh
    source "${ownership_helper}"
fi

systemctl disable --now garnet.service 2>/dev/null || true
rm -f /etc/systemd/system/garnet.service
systemctl daemon-reload
systemctl reset-failed garnet.service 2>/dev/null || true
rm -rf /opt/garnet

if [[ "${purge}" == true ]]; then
    remove_installer_created_user garnet "${created_user_marker}"
    remove_installer_created_group garnet "${created_group_marker}"
    rm -rf /etc/garnet /var/lib/garnet /var/cache/garnet /run/garnet
    echo "Garnet and its configuration, password, and data were removed."
else
    echo "Garnet was removed. Configuration and data were preserved."
    echo "Use --purge to remove /etc/garnet and /var/lib/garnet as well."
fi
