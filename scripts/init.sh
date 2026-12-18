#!/usr/bin/env bash
set -euo pipefail

TARGET_USER="awg-agent"
REPO="RomikB/awg-tunnels"
REF="main"
readonly MASTER_INSTALL_PATH="/usr/local/sbin/awg-master"
readonly SUDOERS_PATH="/etc/sudoers.d/awg-tunnels"

PUBKEY=""
PUBKEY_FILE=""
GENERATE_KEY=0
LOCAL_MASTER=""

TMP_DIR=""
cleanup() {
    if [ -n "${TMP_DIR}" ] && [ -d "${TMP_DIR}" ]; then
        rm -rf "${TMP_DIR}"
    fi
}
trap cleanup EXIT

log() {
    printf '[init] %s\n' "$*"
}

warn() {
    printf '[init] WARNING: %s\n' "$*" >&2
}

die() {
    printf '[init] ERROR: %s\n' "$*" >&2
    exit 1
}

usage() {
    cat <<'EOF'
Usage: init.sh [options]

Initialize a dedicated service user, passwordless sudoers rule, and
/usr/local/sbin/awg-master on Ubuntu 24.04 / 26.04. Must be run as root.

Options:
  --user <name>           Service username to create/configure (default: awg-agent)
  --pubkey <key>          Public SSH key string to add to authorized_keys
  --pubkey-file <path>    Path to a public SSH key file (.pub)
  --generate-key          Generate a new ed25519 keypair, install .pub, print private key once
  --ref <branch-or-tag>   Git branch or tag to download awg-master.sh from (default: main)
  --repo <owner/repo>     GitHub repository (default: RomikB/awg-tunnels)
  --local-master <path>   Install awg-master from a local file instead of downloading
  -h, --help              Show this help message
EOF
}

require_cmd() {
    command -v "$1" >/dev/null 2>&1 || die "Required command not found: $1"
}

parse_args() {
    while [ "$#" -gt 0 ]; do
        case "$1" in
            --user)
                [ "$#" -ge 2 ] || die "--user requires a value"
                TARGET_USER="$2"
                shift 2
                ;;
            --pubkey)
                [ "$#" -ge 2 ] || die "--pubkey requires a value"
                PUBKEY="$2"
                shift 2
                ;;
            --pubkey-file)
                [ "$#" -ge 2 ] || die "--pubkey-file requires a value"
                PUBKEY_FILE="$2"
                shift 2
                ;;
            --generate-key)
                GENERATE_KEY=1
                shift
                ;;
            --ref)
                [ "$#" -ge 2 ] || die "--ref requires a value"
                REF="$2"
                shift 2
                ;;
            --repo)
                [ "$#" -ge 2 ] || die "--repo requires a value"
                REPO="$2"
                shift 2
                ;;
            --local-master)
                [ "$#" -ge 2 ] || die "--local-master requires a value"
                LOCAL_MASTER="$2"
                shift 2
                ;;
            -h|--help)
                usage
                exit 0
                ;;
            *)
                die "Unknown option: $1 (use --help for usage)"
                ;;
        esac
    done
}

check_preflight() {
    [ "$(id -u)" -eq 0 ] || die "This script must be run as root."

    if [[ ! "$TARGET_USER" =~ ^[a-z_][a-z0-9_-]{0,31}$ ]]; then
        die "Invalid username '$TARGET_USER'. Must match ^[a-z_][a-z0-9_-]{0,31}$."
    fi

    local key_modes=0
    [ -n "$PUBKEY" ] && key_modes=$((key_modes + 1))
    [ -n "$PUBKEY_FILE" ] && key_modes=$((key_modes + 1))
    [ "$GENERATE_KEY" -eq 1 ] && key_modes=$((key_modes + 1))
    [ "$key_modes" -le 1 ] || die "Specify at most one of --pubkey, --pubkey-file, or --generate-key."

    if [ -r /etc/os-release ]; then
        # shellcheck disable=SC1091
        . /etc/os-release
        if [ "${ID:-}" != "ubuntu" ] || [[ ! "${VERSION_ID:-}" =~ ^(24|26)\. ]]; then
            warn "Tested on Ubuntu 24.x / 26.x; detected '${PRETTY_NAME:-unknown}'. Proceeding anyway."
        fi
    else
        warn "/etc/os-release not found; cannot verify OS version."
    fi

    require_cmd useradd
    require_cmd passwd
    require_cmd getent
    require_cmd sudo
    require_cmd visudo
    require_cmd install
    require_cmd mktemp
    require_cmd su

    if [ -z "$LOCAL_MASTER" ]; then
        if ! command -v curl >/dev/null 2>&1 && ! command -v wget >/dev/null 2>&1; then
            die "Either 'curl' or 'wget' is required to download awg-master.sh."
        fi
    elif [ ! -f "$LOCAL_MASTER" ]; then
        die "Local master script not found: $LOCAL_MASTER"
    fi

    if [ "$GENERATE_KEY" -eq 1 ]; then
        require_cmd ssh-keygen
    fi
}

ensure_user() {
    if id -u "$TARGET_USER" >/dev/null 2>&1; then
        log "User '$TARGET_USER' already exists; reusing."
    else
        log "Creating service user '$TARGET_USER'..."
        useradd --create-home --shell /bin/bash "$TARGET_USER"
        passwd -l "$TARGET_USER" >/dev/null
    fi

    USER_HOME="$(getent passwd "$TARGET_USER" | cut -d: -f6)"
    [ -n "$USER_HOME" ] && [ -d "$USER_HOME" ] || die "Home directory for '$TARGET_USER' could not be resolved."
}

validate_pubkey() {
    local key="$1"
    [ -n "$key" ] || die "Public SSH key is empty."
    case "$key" in
        ssh-*|ecdsa-sha2-*|sk-ssh-*|sk-ecdsa-*)
            return 0
            ;;
        *)
            die "Invalid public SSH key format. Expected key starting with ssh-, ecdsa-sha2-, sk-ssh-, or sk-ecdsa-."
            ;;
    esac
}

install_authorized_key() {
    local key="$1"
    local ssh_dir="${USER_HOME}/.ssh"
    local auth_keys="${ssh_dir}/authorized_keys"

    install -d -o "$TARGET_USER" -g "$TARGET_USER" -m 0700 "$ssh_dir"
    if [ ! -f "$auth_keys" ]; then
        install -o "$TARGET_USER" -g "$TARGET_USER" -m 0600 /dev/null "$auth_keys"
    else
        chown "$TARGET_USER:$TARGET_USER" "$auth_keys"
        chmod 0600 "$auth_keys"
    fi

    if grep -qxF "$key" "$auth_keys"; then
        log "SSH public key already present in ${auth_keys}."
    else
        printf '%s\n' "$key" >> "$auth_keys"
        log "Added SSH public key to ${auth_keys}."
    fi
}

generate_and_install_keypair() {
    require_cmd ssh-keygen
    local key_path="${TMP_DIR}/id_ed25519"
    local pub_key

    log "Generating ed25519 SSH keypair..."
    ssh-keygen -t ed25519 -N "" -C "awg-tunnels:${TARGET_USER}@$(hostname)" -f "$key_path" >/dev/null
    pub_key="$(tr -d '\r\n' < "${key_path}.pub")"
    validate_pubkey "$pub_key"
    install_authorized_key "$pub_key"

    printf '\n========================================================================\n'
    printf 'PRIVATE SSH KEY (shown ONCE — copy it now into your AwgTunnels client)\n'
    printf '========================================================================\n'
    cat "$key_path"
    printf '========================================================================\n\n'

    rm -f "$key_path" "${key_path}.pub"
}

setup_ssh_key() {
    local key=""

    if [ -n "$PUBKEY" ]; then
        key="$(printf '%s' "$PUBKEY" | tr -d '\r\n')"
        validate_pubkey "$key"
        install_authorized_key "$key"
        return 0
    fi

    if [ -n "$PUBKEY_FILE" ]; then
        [ -f "$PUBKEY_FILE" ] || die "Public key file not found: $PUBKEY_FILE"
        key="$(tr -d '\r\n' < "$PUBKEY_FILE")"
        validate_pubkey "$key"
        install_authorized_key "$key"
        return 0
    fi

    if [ "$GENERATE_KEY" -eq 1 ]; then
        generate_and_install_keypair
        return 0
    fi

    if [ ! -r /dev/tty ]; then
        die "No SSH key option provided and /dev/tty is unavailable. Re-run with --pubkey, --pubkey-file, or --generate-key."
    fi

    printf '\nSSH access setup for user "%s":\n' "$TARGET_USER" >/dev/tty
    printf '  1) Paste an existing public SSH key\n' >/dev/tty
    printf '  2) Generate a new ed25519 keypair on this server (prints private key once)\n' >/dev/tty
    printf '  3) Skip SSH key setup (keep existing authorized_keys)\n' >/dev/tty
    printf 'Choose [1-3]: ' >/dev/tty

    local choice=""
    IFS= read -r choice </dev/tty
    case "$choice" in
        1)
            printf 'Paste public SSH key: ' >/dev/tty
            IFS= read -r key </dev/tty
            key="$(printf '%s' "$key" | tr -d '\r\n')"
            validate_pubkey "$key"
            install_authorized_key "$key"
            ;;
        2)
            generate_and_install_keypair
            ;;
        3)
            log "Skipping SSH key setup."
            ;;
        *)
            die "Invalid choice: '$choice'"
            ;;
    esac
}

install_master_script() {
    local staged="${TMP_DIR}/awg-master.sh"
    local raw_staged="${TMP_DIR}/awg-master.raw"

    if [ -n "$LOCAL_MASTER" ]; then
        log "Installing master script from local file: ${LOCAL_MASTER}"
        cp "$LOCAL_MASTER" "$raw_staged"
    else
        local url="https://raw.githubusercontent.com/${REPO}/${REF}/scripts/awg-master.sh"
        log "Downloading master script from ${url}..."
        if command -v curl >/dev/null 2>&1; then
            curl -fsSL "$url" -o "$raw_staged"
        else
            wget -qO "$raw_staged" "$url"
        fi
    fi

    [ -s "$raw_staged" ] || die "Downloaded master script is empty."
    tr -d '\r' < "$raw_staged" > "$staged"

    local first_line
    IFS= read -r first_line < "$staged" || true
    [[ "$first_line" == \#!* ]] || die "Master script does not start with a valid shebang (#!)."

    install -o root -g root -m 0700 "$staged" "$MASTER_INSTALL_PATH"
    log "Installed ${MASTER_INSTALL_PATH} (owner root:root, mode 0700)."
}

configure_sudoers() {
    local staged_sudoers="${TMP_DIR}/sudoers"

    cat > "$staged_sudoers" <<EOF
# Managed by awg-tunnels init.sh
Defaults:${TARGET_USER} !requiretty
${TARGET_USER} ALL=(root) NOPASSWD: ${MASTER_INSTALL_PATH}
EOF

    visudo -cf "$staged_sudoers" >/dev/null || die "visudo validation failed."
    install -o root -g root -m 0440 "$staged_sudoers" "$SUDOERS_PATH"
    log "Configured passwordless sudo at ${SUDOERS_PATH} (mode 0440)."
}

self_check() {
    local check_output
    log "Running post-install self-check..."
    check_output="$(su -s /bin/bash "$TARGET_USER" -c "sudo -n ${MASTER_INSTALL_PATH} --version")"
    log "Self-check passed: ${check_output}"
}

print_summary() {
    local host_ip
    host_ip="$(hostname -I 2>/dev/null | awk '{print $1}')"
    [ -n "$host_ip" ] || host_ip="<server-ip>"

    cat <<EOF

Initialization complete!
  Service user : ${TARGET_USER}
  Master script: ${MASTER_INSTALL_PATH} (root:root, 0700)
  Sudoers file : ${SUDOERS_PATH} (root:root, 0440)

Test from your client machine:
  ssh ${TARGET_USER}@${host_ip} "sudo ${MASTER_INSTALL_PATH} status"
EOF
}

main() {
    parse_args "$@"
    check_preflight
    TMP_DIR="$(mktemp -d)"
    ensure_user
    setup_ssh_key
    install_master_script
    configure_sudoers
    self_check
    print_summary
}

main "$@"
