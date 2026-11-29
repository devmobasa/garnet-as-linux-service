#!/usr/bin/env bash
set -Eeuo pipefail

repository_root="$(cd -- "$(dirname -- "${BASH_SOURCE[0]}")/.." && pwd)"
temporary_unit="$(mktemp --suffix=.service)"
trap 'rm -f -- "${temporary_unit}"' EXIT

sed \
    's#^ExecStart=/opt/garnet/current/GarnetService\($\| \)#ExecStart=/usr/bin/true\1#' \
    "${repository_root}/deploy/garnet.service" >"${temporary_unit}"

systemd-analyze verify "${temporary_unit}"
systemd-analyze security --offline=yes "${repository_root}/deploy/garnet.service"
