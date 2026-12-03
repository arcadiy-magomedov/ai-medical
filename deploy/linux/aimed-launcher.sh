#!/usr/bin/env bash
# Installed to /usr/local/bin/aimed by deploy/linux/install-or-update.sh (ADR-011).
# Delegates operator CLI invocations to dedicated system account 'aimed-svc' with
# /etc/aimed/aimed.env loaded, keeping SQLCipher vaults strictly 0700/0600 owned by aimed-svc.
set -euo pipefail

readonly AIMED_SERVICE_USER="aimed-svc"
readonly AIMED_SERVICE_USER_DROPIN="/etc/systemd/system/aimed-bot.service.d/service-user.conf"
readonly AIMED_ENV_FILE="/etc/aimed/aimed.env"
readonly AIMED_BIN="/opt/aimed/current/bin/aimed"

EFFECTIVE_SERVICE_USER="${AIMED_SERVICE_USER}"
if [[ -r "${AIMED_SERVICE_USER_DROPIN}" ]]; then
    _configured_user="$(sed -n -E 's/^[[:space:]]*User=([A-Za-z0-9._-]+)[[:space:]]*$/\1/p' "${AIMED_SERVICE_USER_DROPIN}" | tail -n 1 || true)"
    if [[ -n "${_configured_user}" ]]; then
        EFFECTIVE_SERVICE_USER="${_configured_user}"
    fi
fi

if [[ "$(id -un)" != "${EFFECTIVE_SERVICE_USER}" ]]; then
    if ! command -v sudo >/dev/null 2>&1; then
        echo "error: 'sudo' is required when running 'aimed' as '$(id -un)' (must run as '${EFFECTIVE_SERVICE_USER}')." >&2
        exit 1
    fi
    SELF_SCRIPT="$(readlink -f -- "$0")"
    # Re-enter this launcher as the configured vault owner before exec-ing /opt/aimed/current/bin/aimed
    # because /etc/aimed (0700) and /etc/aimed/aimed.env (0600) are readable only by that account.
    exec sudo -H -u "${EFFECTIVE_SERVICE_USER}" -- "${SELF_SCRIPT}" "$@"
fi

if [[ ! -x "${AIMED_BIN}" ]]; then
    echo "error: aimed binary not found or not executable at '${AIMED_BIN}'." >&2
    exit 1
fi

# Preserve explicit environment overrides passed directly under aimed-svc over aimed.env defaults
_caller_dataroot="${AIMED__DATAROOT:-}"
_caller_botusername="${TELEGRAM__BOTUSERNAME:-}"

if [[ -f "${AIMED_ENV_FILE}" ]]; then
    set -a
    # shellcheck disable=SC1090
    . "${AIMED_ENV_FILE}"
    set +a
fi

if [[ -n "${_caller_dataroot}" ]]; then
    export AIMED__DATAROOT="${_caller_dataroot}"
fi
if [[ -n "${_caller_botusername}" ]]; then
    export TELEGRAM__BOTUSERNAME="${_caller_botusername}"
fi
export COPILOT_TELEMETRY_DISABLED="${COPILOT_TELEMETRY_DISABLED:-true}"

exec "${AIMED_BIN}" "$@"
