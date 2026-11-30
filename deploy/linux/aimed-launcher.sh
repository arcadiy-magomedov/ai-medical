#!/usr/bin/env bash
# Installed to /usr/local/bin/aimed by deploy/linux/install-or-update.sh (ADR-011).
# Delegates operator CLI invocations to dedicated system account 'aimed-svc' with
# /etc/aimed/aimed.env loaded, keeping SQLCipher vaults strictly 0700/0600 owned by aimed-svc.
set -euo pipefail

readonly AIMED_SERVICE_USER="aimed-svc"
readonly AIMED_ENV_FILE="/etc/aimed/aimed.env"
readonly AIMED_BIN="/opt/aimed/current/bin/aimed"

if [[ "$(id -un)" != "${AIMED_SERVICE_USER}" ]]; then
    if ! command -v sudo >/dev/null 2>&1; then
        echo "error: 'sudo' is required when running 'aimed' as '$(id -un)' (must run as '${AIMED_SERVICE_USER}')." >&2
        exit 1
    fi
    SELF_SCRIPT="$(readlink -f -- "$0")"
    # Re-enter this launcher as 'aimed-svc' before exec-ing /opt/aimed/current/bin/aimed
    # because /etc/aimed (0700) and /etc/aimed/aimed.env (0600) are readable only by 'aimed-svc'
    # and sudo resets caller environment variables by default.
    exec sudo -H -u "${AIMED_SERVICE_USER}" -- "${SELF_SCRIPT}" "$@"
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
