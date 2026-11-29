#!/usr/bin/env bash
set -Eeuo pipefail

if (( EUID != 0 )); then
    echo "This command must run as root. Use: sudo ./start.sh" >&2
    exit 1
fi

systemctl start garnet.service
systemctl --no-pager --full status garnet.service
