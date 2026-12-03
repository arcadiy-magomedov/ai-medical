#!/usr/bin/env bash
# Turnkey Linux installer, atomic symlink updater, and OS-reinstall vault re-attacher for ai-medical (ADR-011).
set -euo pipefail

readonly DEFAULT_REPO="arcadiy-magomedov/ai-medical"
readonly DEFAULT_DATA_ROOT="/var/lib/aimed"
readonly INSTALL_ROOT="/opt/aimed"
readonly RELEASES_DIR="${INSTALL_ROOT}/releases"
readonly CURRENT_LINK="${INSTALL_ROOT}/current"
readonly CONFIG_DIR="/etc/aimed"
readonly ENV_FILE="${CONFIG_DIR}/aimed.env"
readonly LAUNCHER_DEST="/usr/local/bin/aimed"
readonly SYSTEMD_UNIT_DEST="/etc/systemd/system/aimed-bot.service"
readonly SYSTEMD_DROPIN_DIR="/etc/systemd/system/aimed-bot.service.d"
readonly SYSTEMD_DROPIN_FILE="${SYSTEMD_DROPIN_DIR}/data-root.conf"
readonly SYSTEMD_SERVICE_USER_DROPIN_FILE="${SYSTEMD_DROPIN_DIR}/service-user.conf"
readonly SERVICE_USER="aimed-svc"
readonly KEEP_RELEASES=3

usage() {
    cat <<'EOF'
Usage:
  sudo ./install-or-update.sh [options]

Options:
  --archive <path>      Install/update from a local aimed-vX.Y.Z-linux-<rid>.tar.gz bundle
  --checksums <path>    Explicit SHA256SUMS.txt path when using --archive (default: adjacent SHA256SUMS*.txt)
  --version <vX.Y.Z>    Download a specific release tag from GitHub Releases (default: latest release)
  --data-root <path>    Vault root directory (default: /var/lib/aimed on initial install;
                        persisted in /etc/aimed/aimed.env and preserved across updates & OS reinstalls)
  --service-user <user> Linux account to run aimed-bot.service and own vaults (default: aimed-svc;
                        pass an existing user such as your login user to reuse gh/Copilot CLI auth directly)
  --repo <owner/name>   GitHub repository slug (default: arcadiy-magomedov/ai-medical)
  --rollback <vX.Y.Z>   Atomically repoint /opt/aimed/current to an installed release and restart daemon
  -h, --help            Show this help message
EOF
}

log() {
    printf '==> %s\n' "$*"
}

die() {
    printf 'error: %s\n' "$*" >&2
    exit 1
}

detect_rid() {
    local arch
    arch="$(uname -m)"
    case "${arch}" in
        x86_64|amd64)
            printf 'linux-x64\n'
            ;;
        aarch64|arm64)
            printf 'linux-arm64\n'
            ;;
        *)
            die "unsupported CPU architecture '${arch}' (supported: x86_64/linux-x64, aarch64/linux-arm64)."
            ;;
    esac
}

validate_version_tag() {
    local ver="$1"
    if [[ ! "${ver}" =~ ^v[0-9]+\.[0-9]+\.[0-9]+(-[0-9A-Za-z._-]+)?$ ]]; then
        die "invalid version tag '${ver}' (expected vMAJOR.MINOR.PATCH[-PRERELEASE])."
    fi
}

validate_data_root() {
    local path="$1"
    if [[ ! "${path}" =~ ^/[A-Za-z0-9._/-]+$ ]]; then
        die "--data-root '${path}' must be a canonical absolute path containing only [A-Za-z0-9._/-]."
    fi
    if [[ "${path}" == "/" || "${path}" == *".."* ]]; then
        die "--data-root '${path}' contains prohibited root or parent-traversal segments."
    fi
    if [[ "${path}" == "${INSTALL_ROOT}" || "${path}" == "${INSTALL_ROOT}/"* ]]; then
        die "--data-root '${path}' must live outside '${INSTALL_ROOT}' so release pruning never touches vault data."
    fi
    if [[ "${path}" == "/home" || "${path}" == /home/* || "${path}" == "/root" || "${path}" == /root/* ]]; then
        die "--data-root '${path}' must live outside /home and /root (aimed-bot.service enforces ProtectHome=true)."
    fi
}

read_env_value() {
    local file="$1"
    local key="$2"
    if [[ ! -f "${file}" ]]; then
        return 0
    fi
    sed -n -E "s/^[[:space:]]*${key}=['\"]?([^#'\"[:space:]]+)['\"]?[[:space:]]*$/\1/p" "${file}" | tail -n 1
}

is_env_configured() {
    if [[ ! -f "${ENV_FILE}" ]]; then
        return 1
    fi
    local bot_token bot_username
    bot_token="$(read_env_value "${ENV_FILE}" "TELEGRAM__BOTTOKEN")"
    bot_username="$(read_env_value "${ENV_FILE}" "TELEGRAM__BOTUSERNAME")"
    if [[ -z "${bot_token}" || "${bot_token}" == "000000000:AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA" ]]; then
        return 1
    fi
    if [[ -z "${bot_username}" || "${bot_username}" == "your_medical_bot" ]]; then
        return 1
    fi
    return 0
}

read_configured_service_user() {
    if [[ -f "${SYSTEMD_SERVICE_USER_DROPIN_FILE}" ]]; then
        sed -n -E 's/^[[:space:]]*User=([A-Za-z0-9._-]+)[[:space:]]*$/\1/p' "${SYSTEMD_SERVICE_USER_DROPIN_FILE}" | tail -n 1
    fi
}

validate_service_user() {
    local user="$1"
    if [[ ! "${user}" =~ ^[a-z_][a-z0-9._-]{0,31}$ ]]; then
        die "--service-user '${user}' is not a valid Linux username."
    fi
    if [[ "${user}" == "root" ]]; then
        die "--service-user must not be 'root'."
    fi
}

ensure_service_user() {
    local target_user="$1"
    local data_root="$2"
    if [[ "${target_user}" == "${SERVICE_USER}" ]]; then
        if ! getent group "${SERVICE_USER}" >/dev/null 2>&1; then
            log "Creating system group '${SERVICE_USER}'..."
            groupadd --system "${SERVICE_USER}"
        fi

        if ! id -u "${SERVICE_USER}" >/dev/null 2>&1; then
            local nologin_shell="/usr/sbin/nologin"
            if [[ ! -x "${nologin_shell}" ]]; then
                if [[ -x "/sbin/nologin" ]]; then
                    nologin_shell="/sbin/nologin"
                else
                    nologin_shell="/bin/false"
                fi
            fi
            log "Creating dedicated system account '${SERVICE_USER}'..."
            useradd \
                --system \
                --gid "${SERVICE_USER}" \
                --home-dir "${data_root}" \
                --no-create-home \
                --shell "${nologin_shell}" \
                --comment "ai-medical Bot Host and Vault Service" \
                "${SERVICE_USER}"
        else
            local current_home
            current_home="$(getent passwd "${SERVICE_USER}" | cut -d: -f6 || true)"
            if [[ -n "${current_home}" && "${current_home}" != "${data_root}" ]]; then
                log "Updating '${SERVICE_USER}' home directory from '${current_home}' to '${data_root}'..."
                usermod -d "${data_root}" "${SERVICE_USER}" || true
            fi
        fi
    else
        id -u "${target_user}" >/dev/null 2>&1 || die "--service-user '${target_user}' does not exist on this host."
    fi
}

verify_archive_checksum() {
    local archive_path="$1"
    local checksums_path="$2"
    local archive_dir archive_name expected_line

    [[ -f "${archive_path}" ]] || die "archive not found: ${archive_path}"
    [[ -f "${checksums_path}" ]] || die "checksum file not found: ${checksums_path}"

    archive_dir="$(cd "$(dirname "${archive_path}")" && pwd)"
    archive_name="$(basename "${archive_path}")"

    expected_line="$(grep -E "^[0-9a-fA-F]{64}[[:space:]]+\*?$(printf '%s' "${archive_name}" | sed 's/[.[\*^$()+?{|]/\\&/g')$" "${checksums_path}" | head -n 1 || true)"
    if [[ -z "${expected_line}" ]]; then
        die "no SHA-256 entry found for '${archive_name}' in '${checksums_path}'."
    fi

    log "Verifying SHA-256 digest for '${archive_name}'..."
    (cd "${archive_dir}" && printf '%s\n' "${expected_line}" | sha256sum --check --status -) \
        || die "SHA-256 verification FAILED for '${archive_name}'."
}

systemd_available() {
    [[ -d /run/systemd/system ]] && command -v systemctl >/dev/null 2>&1
}

write_systemd_data_root_dropin() {
    local data_root="$1"
    local target_user="$2"
    local target_group="$3"
    local target_home="$4"

    install -d -m 0755 -o root -g root "${SYSTEMD_DROPIN_DIR}"
    cat > "${SYSTEMD_DROPIN_FILE}" <<EOF
# Managed by deploy/linux/install-or-update.sh — do not edit manually.
# Grants ProtectSystem=strict write access to the configured AIMED__DATAROOT mount.
[Service]
ReadWritePaths=${data_root}
EOF
    chmod 0644 "${SYSTEMD_DROPIN_FILE}"

    if [[ "${target_user}" == "${SERVICE_USER}" ]]; then
        cat > "${SYSTEMD_SERVICE_USER_DROPIN_FILE}" <<EOF
# Managed by deploy/linux/install-or-update.sh — do not edit manually.
[Service]
User=${target_user}
Group=${target_group}
Environment="HOME=${data_root}"
EOF
    else
        local protect_home_setting="true"
        if [[ "${target_home}" == /home/* || "${target_home}" == /root || "${target_home}" == /root/* ]]; then
            protect_home_setting="read-only"
        fi
        cat > "${SYSTEMD_SERVICE_USER_DROPIN_FILE}" <<EOF
# Managed by deploy/linux/install-or-update.sh — do not edit manually.
# Runs aimed-bot under '${target_user}' with read-only access to '${target_home}' for gh/Copilot CLI auth.
[Service]
User=${target_user}
Group=${target_group}
ProtectHome=${protect_home_setting}
Environment="HOME=${target_home}"
EOF
    fi
    chmod 0644 "${SYSTEMD_SERVICE_USER_DROPIN_FILE}"
}

prune_old_releases() {
    local active_target
    active_target="$(readlink -f -- "${CURRENT_LINK}" || true)"

    local -a release_dirs=()
    while IFS= read -r entry; do
        [[ -n "${entry}" ]] && release_dirs+=("${entry}")
    done < <(find "${RELEASES_DIR}" -mindepth 1 -maxdepth 1 -type d -printf '%T@ %p\n' | sort -rn | awk '{print $2}')

    local max_previous=$((KEEP_RELEASES - 1))
    local previous_kept=0
    local dir resolved
    for dir in "${release_dirs[@]}"; do
        resolved="$(readlink -f -- "${dir}")"
        if [[ "${resolved}" == "${active_target}" ]]; then
            continue
        fi
        if (( previous_kept < max_previous )); then
            previous_kept=$((previous_kept + 1))
            continue
        fi
        log "Pruning superseded release '${dir}' (retaining active + ${max_previous} previous = ${KEEP_RELEASES} total)..."
        rm -rf -- "${dir}"
    done
}

perform_rollback() {
    local target_ver="$1"
    validate_version_tag "${target_ver}"
    local target_dir="${RELEASES_DIR}/${target_ver}"
    [[ -x "${target_dir}/bin/AiMedical.Bot.Host" && -x "${target_dir}/bin/aimed" ]] \
        || die "release '${target_ver}' is not installed under '${RELEASES_DIR}'."

    if [[ -f "${target_dir}/deploy/linux/aimed-launcher.sh" ]]; then
        install -m 0755 -o root -g root "${target_dir}/deploy/linux/aimed-launcher.sh" "${LAUNCHER_DEST}"
    fi
    log "Atomically flipping '${CURRENT_LINK}' -> '${target_dir}'..."
    ln -sfn "${target_dir}" "${CURRENT_LINK}"

    if systemd_available && is_env_configured; then
        log "Restarting aimed-bot.service..."
        systemctl restart aimed-bot.service
    fi
    log "Rollback to ${target_ver} complete."
}

ARCHIVE_PATH=""
CHECKSUMS_PATH=""
REQUESTED_VERSION=""
EXPLICIT_DATA_ROOT=""
EXPLICIT_SERVICE_USER=""
REPO="${AIMED_GITHUB_REPO:-${DEFAULT_REPO}}"
ROLLBACK_VERSION=""

while [[ $# -gt 0 ]]; do
    case "$1" in
        --archive)
            [[ $# -ge 2 ]] || die "--archive requires a file path."
            ARCHIVE_PATH="$2"
            shift 2
            ;;
        --checksums)
            [[ $# -ge 2 ]] || die "--checksums requires a file path."
            CHECKSUMS_PATH="$2"
            shift 2
            ;;
        --version)
            [[ $# -ge 2 ]] || die "--version requires a tag (e.g., v0.1.0)."
            REQUESTED_VERSION="$2"
            shift 2
            ;;
        --data-root)
            [[ $# -ge 2 ]] || die "--data-root requires an absolute directory path."
            EXPLICIT_DATA_ROOT="$2"
            shift 2
            ;;
        --service-user)
            [[ $# -ge 2 ]] || die "--service-user requires a Linux username."
            EXPLICIT_SERVICE_USER="$2"
            shift 2
            ;;
        --repo)
            [[ $# -ge 2 ]] || die "--repo requires owner/name."
            REPO="$2"
            shift 2
            ;;
        --rollback)
            [[ $# -ge 2 ]] || die "--rollback requires an installed version tag (e.g., v0.1.0)."
            ROLLBACK_VERSION="$2"
            shift 2
            ;;
        -h|--help)
            usage
            exit 0
            ;;
        *)
            die "unknown option '$1' (run with --help for usage)."
            ;;
    esac
done

if [[ "$(id -u)" -ne 0 ]]; then
    die "install-or-update.sh must be executed as root (e.g., sudo ./install-or-update.sh)."
fi

if [[ -n "${ROLLBACK_VERSION}" ]]; then
    perform_rollback "${ROLLBACK_VERSION}"
    exit 0
fi

# Resolve effective AIMED__DATAROOT:
#   1. Explicit --data-root <path> flag
#   2. Existing AIMED__DATAROOT in /etc/aimed/aimed.env (preserved across updates)
#   3. Caller environment AIMED__DATAROOT (if set)
#   4. Default /var/lib/aimed
EXISTING_ENV_DATA_ROOT="$(read_env_value "${ENV_FILE}" "AIMED__DATAROOT")"
if [[ -n "${EXPLICIT_DATA_ROOT}" ]]; then
    DATA_ROOT="${EXPLICIT_DATA_ROOT%/}"
elif [[ -n "${EXISTING_ENV_DATA_ROOT}" ]]; then
    DATA_ROOT="${EXISTING_ENV_DATA_ROOT%/}"
elif [[ -n "${AIMED__DATAROOT:-}" ]]; then
    DATA_ROOT="${AIMED__DATAROOT%/}"
else
    DATA_ROOT="${DEFAULT_DATA_ROOT}"
fi
validate_data_root "${DATA_ROOT}"

RID="$(detect_rid)"
install -d -m 0755 -o root -g root "${INSTALL_ROOT}" "${RELEASES_DIR}"

STAGE_DIR="${INSTALL_ROOT}/.staging.$$"
cleanup() {
    rm -rf -- "${STAGE_DIR}"
}
trap cleanup EXIT
install -d -m 0700 -o root -g root "${STAGE_DIR}"

if [[ -n "${ARCHIVE_PATH}" ]]; then
    [[ -f "${ARCHIVE_PATH}" ]] || die "archive file '${ARCHIVE_PATH}' does not exist."
    ARCHIVE_BASENAME="$(basename "${ARCHIVE_PATH}")"

    if [[ -z "${REQUESTED_VERSION}" ]]; then
        if [[ "${ARCHIVE_BASENAME}" =~ ^aimed-(v[0-9]+\.[0-9]+\.[0-9]+(-[0-9A-Za-z._-]+)?)-linux-(x64|arm64)\.tar\.gz$ ]]; then
            REQUESTED_VERSION="${BASH_REMATCH[1]}"
        fi
    fi

    if [[ -z "${CHECKSUMS_PATH}" ]]; then
        ARCHIVE_PARENT="$(cd "$(dirname "${ARCHIVE_PATH}")" && pwd)"
        if [[ -f "${ARCHIVE_PARENT}/SHA256SUMS.txt" ]]; then
            CHECKSUMS_PATH="${ARCHIVE_PARENT}/SHA256SUMS.txt"
        elif [[ -f "${ARCHIVE_PARENT}/SHA256SUMS-${RID}.txt" ]]; then
            CHECKSUMS_PATH="${ARCHIVE_PARENT}/SHA256SUMS-${RID}.txt"
        else
            die "SHA256SUMS.txt not found alongside '${ARCHIVE_PATH}' (supply --checksums <path>)."
        fi
    fi
    verify_archive_checksum "${ARCHIVE_PATH}" "${CHECKSUMS_PATH}"
else
    command -v curl >/dev/null 2>&1 || die "'curl' is required to download releases from GitHub."

    if [[ -z "${REQUESTED_VERSION}" || "${REQUESTED_VERSION}" == "latest" ]]; then
        log "Resolving latest release tag from '${REPO}'..."
        REQUESTED_VERSION="$(
            curl --proto '=https' --tlsv1.2 -fsSL \
                -H "Accept: application/vnd.github+json" \
                "https://api.github.com/repos/${REPO}/releases/latest" \
            | sed -n -E 's/.*"tag_name"[[:space:]]*:[[:space:]]*"([^"]+)".*/\1/p' \
            | head -n 1
        )"
        [[ -n "${REQUESTED_VERSION}" ]] || die "unable to determine latest release tag from GitHub API for '${REPO}'."
    elif [[ "${REQUESTED_VERSION}" != v* ]]; then
        REQUESTED_VERSION="v${REQUESTED_VERSION}"
    fi

    validate_version_tag "${REQUESTED_VERSION}"
    ARCHIVE_BASENAME="aimed-${REQUESTED_VERSION}-${RID}.tar.gz"
    ARCHIVE_PATH="${STAGE_DIR}/${ARCHIVE_BASENAME}"
    CHECKSUMS_PATH="${STAGE_DIR}/SHA256SUMS.txt"
    RELEASE_BASE_URL="https://github.com/${REPO}/releases/download/${REQUESTED_VERSION}"

    log "Downloading ${ARCHIVE_BASENAME} and SHA256SUMS.txt (${REQUESTED_VERSION})..."
    curl --proto '=https' --tlsv1.2 -fsSL -o "${CHECKSUMS_PATH}" "${RELEASE_BASE_URL}/SHA256SUMS.txt"
    curl --proto '=https' --tlsv1.2 -fsSL -o "${ARCHIVE_PATH}" "${RELEASE_BASE_URL}/${ARCHIVE_BASENAME}"
    verify_archive_checksum "${ARCHIVE_PATH}" "${CHECKSUMS_PATH}"
fi

mkdir -p "${STAGE_DIR}/extracted"
tar -xzf "${ARCHIVE_PATH}" -C "${STAGE_DIR}/extracted"

if [[ -z "${REQUESTED_VERSION}" && -f "${STAGE_DIR}/extracted/VERSION" ]]; then
    REQUESTED_VERSION="$(tr -d '[:space:]' < "${STAGE_DIR}/extracted/VERSION")"
fi
[[ -n "${REQUESTED_VERSION}" ]] || die "unable to determine release version; specify --version vX.Y.Z."
validate_version_tag "${REQUESTED_VERSION}"

[[ -f "${STAGE_DIR}/extracted/bin/AiMedical.Bot.Host" ]] || die "bundle missing bin/AiMedical.Bot.Host."
[[ -f "${STAGE_DIR}/extracted/bin/aimed" ]] || die "bundle missing bin/aimed."
[[ -f "${STAGE_DIR}/extracted/deploy/linux/aimed-launcher.sh" ]] || die "bundle missing deploy/linux/aimed-launcher.sh."
[[ -f "${STAGE_DIR}/extracted/deploy/linux/aimed-bot.service" ]] || die "bundle missing deploy/linux/aimed-bot.service."

chown -R root:root "${STAGE_DIR}/extracted"
chmod 0755 \
    "${STAGE_DIR}/extracted/bin/AiMedical.Bot.Host" \
    "${STAGE_DIR}/extracted/bin/aimed" \
    "${STAGE_DIR}/extracted/deploy/linux/aimed-launcher.sh" \
    "${STAGE_DIR}/extracted/deploy/linux/install-or-update.sh"
find "${STAGE_DIR}/extracted/bin" -type f -name "copilot*" -exec chmod 0755 {} +
chmod 0644 "${STAGE_DIR}/extracted/deploy/linux/aimed-bot.service"

EXISTING_SERVICE_USER="$(read_configured_service_user)"
if [[ -n "${EXPLICIT_SERVICE_USER}" ]]; then
    EFFECTIVE_SERVICE_USER="${EXPLICIT_SERVICE_USER}"
elif [[ -n "${EXISTING_SERVICE_USER}" ]]; then
    EFFECTIVE_SERVICE_USER="${EXISTING_SERVICE_USER}"
else
    EFFECTIVE_SERVICE_USER="${SERVICE_USER}"
fi
validate_service_user "${EFFECTIVE_SERVICE_USER}"

ensure_service_user "${EFFECTIVE_SERVICE_USER}" "${DATA_ROOT}"
EFFECTIVE_SERVICE_GROUP="$(id -gn "${EFFECTIVE_SERVICE_USER}")"
EFFECTIVE_SERVICE_HOME="$(getent passwd "${EFFECTIVE_SERVICE_USER}" | cut -d: -f6)"
[[ -n "${EFFECTIVE_SERVICE_HOME}" ]] || EFFECTIVE_SERVICE_HOME="${DATA_ROOT}"

# Harden /etc/aimed and vault --data-root (strict 0700/0600 owned by service user; safe across OS reinstalls)
log "Ensuring strict 0700/0600 ACLs on '${CONFIG_DIR}' and vault '${DATA_ROOT}' (owner: ${EFFECTIVE_SERVICE_USER}:${EFFECTIVE_SERVICE_GROUP})..."
install -d -m 0700 -o "${EFFECTIVE_SERVICE_USER}" -g "${EFFECTIVE_SERVICE_GROUP}" "${CONFIG_DIR}"
install -d -m 0700 -o "${EFFECTIVE_SERVICE_USER}" -g "${EFFECTIVE_SERVICE_GROUP}" \
    "${DATA_ROOT}" \
    "${DATA_ROOT}/keys" \
    "${DATA_ROOT}/users" \
    "${DATA_ROOT}/runtime"
install -d -m 0700 -o "${EFFECTIVE_SERVICE_USER}" -g "${EFFECTIVE_SERVICE_GROUP}" "${DATA_ROOT}/runtime/copilot-state"
install -d -m 0500 -o "${EFFECTIVE_SERVICE_USER}" -g "${EFFECTIVE_SERVICE_GROUP}" "${DATA_ROOT}/runtime/empty-jail"

chown -R "${EFFECTIVE_SERVICE_USER}:${EFFECTIVE_SERVICE_GROUP}" "${DATA_ROOT}"
chmod 0700 "${DATA_ROOT}" "${DATA_ROOT}/keys" "${DATA_ROOT}/users" "${DATA_ROOT}/runtime"
chmod 0700 "${DATA_ROOT}/runtime/copilot-state"
chmod 0500 "${DATA_ROOT}/runtime/empty-jail"
find "${DATA_ROOT}/keys" "${DATA_ROOT}/users" -type d -exec chmod 0700 {} +
find "${DATA_ROOT}/keys" "${DATA_ROOT}/users" -type f -exec chmod 0600 {} +
find "${DATA_ROOT}" -maxdepth 1 -type f -name "control.db*" -exec chmod 0600 {} +

# Persist AIMED__DATAROOT in /etc/aimed/aimed.env without overwriting existing secrets
if [[ ! -f "${ENV_FILE}" ]]; then
    ENV_TEMPLATE="${STAGE_DIR}/extracted/.env.example"
    if [[ ! -f "${ENV_TEMPLATE}" ]]; then
        ENV_TEMPLATE="${STAGE_DIR}/extracted/deploy/linux/aimed.env.example"
    fi
    [[ -f "${ENV_TEMPLATE}" ]] || die "bundle missing .env.example template."
    log "Initializing '${ENV_FILE}' (mode 0600, AIMED__DATAROOT=${DATA_ROOT})..."
    install -m 0600 -o "${EFFECTIVE_SERVICE_USER}" -g "${EFFECTIVE_SERVICE_GROUP}" "${ENV_TEMPLATE}" "${ENV_FILE}"
    sed -i -E "s|^AIMED__DATAROOT=.*|AIMED__DATAROOT=${DATA_ROOT}|" "${ENV_FILE}"
elif [[ -n "${EXPLICIT_DATA_ROOT}" || -z "${EXISTING_ENV_DATA_ROOT}" ]]; then
    log "Persisting AIMED__DATAROOT=${DATA_ROOT} in '${ENV_FILE}'..."
    if grep -q -E '^[[:space:]]*AIMED__DATAROOT=' "${ENV_FILE}"; then
        sed -i -E "s|^[[:space:]]*AIMED__DATAROOT=.*|AIMED__DATAROOT=${DATA_ROOT}|" "${ENV_FILE}"
    else
        printf '\nAIMED__DATAROOT=%s\n' "${DATA_ROOT}" >> "${ENV_FILE}"
    fi
fi
chown "${EFFECTIVE_SERVICE_USER}:${EFFECTIVE_SERVICE_GROUP}" "${ENV_FILE}"
chmod 0600 "${ENV_FILE}"

# Stage into /opt/aimed/releases/<version>/ and atomically flip /opt/aimed/current
TARGET_RELEASE_DIR="${RELEASES_DIR}/${REQUESTED_VERSION}"
REPLACED_BACKUP=""
if [[ -d "${TARGET_RELEASE_DIR}" ]]; then
    REPLACED_BACKUP="${RELEASES_DIR}/.replaced-${REQUESTED_VERSION}.$$"
    mv "${TARGET_RELEASE_DIR}" "${REPLACED_BACKUP}"
fi
mv "${STAGE_DIR}/extracted" "${TARGET_RELEASE_DIR}"
touch "${TARGET_RELEASE_DIR}"

log "Installing CLI launcher '${LAUNCHER_DEST}' and flipping '${CURRENT_LINK}' -> '${TARGET_RELEASE_DIR}'..."
install -m 0755 -o root -g root "${TARGET_RELEASE_DIR}/deploy/linux/aimed-launcher.sh" "${LAUNCHER_DEST}"
ln -sfn "${TARGET_RELEASE_DIR}" "${CURRENT_LINK}"

if [[ -n "${REPLACED_BACKUP}" && -d "${REPLACED_BACKUP}" ]]; then
    rm -rf -- "${REPLACED_BACKUP}"
fi

# Install systemd unit + ReadWritePaths/service-user drop-ins and reload/restart if configured
install -m 0644 -o root -g root "${TARGET_RELEASE_DIR}/deploy/linux/aimed-bot.service" "${SYSTEMD_UNIT_DEST}"
write_systemd_data_root_dropin "${DATA_ROOT}" "${EFFECTIVE_SERVICE_USER}" "${EFFECTIVE_SERVICE_GROUP}" "${EFFECTIVE_SERVICE_HOME}"

if systemd_available; then
    systemctl daemon-reload
    systemctl enable aimed-bot.service >/dev/null 2>&1 || true
    if is_env_configured; then
        log "Restarting aimed-bot.service (vault at '${DATA_ROOT}' preserved intact)..."
        systemctl restart aimed-bot.service
    else
        log "Installed aimed-bot.service (not started yet: configure TELEGRAM__BOTTOKEN & TELEGRAM__BOTUSERNAME in ${ENV_FILE}, run 'aimed doctor', then 'sudo systemctl start aimed-bot.service')."
    fi
else
    log "systemd is not active in this environment; installed unit files without daemon-reload/restart."
fi

prune_old_releases

log "Successfully installed ai-medical ${REQUESTED_VERSION} (${RID})."
log "  Active release: $(readlink -f -- "${CURRENT_LINK}")"
log "  Vault DataRoot: ${DATA_ROOT}"
log "  Admin CLI:      aimed (e.g., aimed doctor | aimed user create --display-name \"Alex\")"
