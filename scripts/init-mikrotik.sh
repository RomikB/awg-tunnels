#!/usr/bin/env bash
set -euo pipefail

TARGET_USER="awg-agent"
REPO="RomikB/awg-tunnels"
REF="main"
readonly LINUX_MASTER_PATH="/usr/local/sbin/awg-master"
readonly MT_MASTER_PATH="/usr/local/sbin/awg-master-mikrotik"
readonly SUDOERS_PATH="/etc/sudoers.d/awg-tunnels"
readonly STATE_DIR="/etc/awg-tunnels"
readonly MT_CONFIG_PATH="${STATE_DIR}/mikrotik.conf"

PUBKEY=""
PUBKEY_FILE=""
GENERATE_KEY=0
LOCAL_MASTER=""
PRINT_ROUTEROS_ONLY=0
SKIP_MIKROTIK=0

TMP_DIR=""
cleanup() {
    if [ -n "${TMP_DIR}" ] && [ -d "${TMP_DIR}" ]; then
        rm -rf "${TMP_DIR}"
    fi
}
trap cleanup EXIT

log() {
    printf '[init-mikrotik] %s\n' "$*"
}

warn() {
    printf '[init-mikrotik] WARNING: %s\n' "$*" >&2
}

die() {
    printf '[init-mikrotik] ERROR: %s\n' "$*" >&2
    exit 1
}

usage() {
    cat <<'EOF'
Usage: init-mikrotik.sh [options]

Initialize a Gentoo Linux relay host for managing a MikroTik RouterOS v7 router
via plain HTTP REST API (no SSL, no router profiles, no package installation).
Must be run as root.

Options:
  --user <name>           Service username to create/configure (default: awg-agent)
  --pubkey <key>          Public SSH key string to add to authorized_keys
  --pubkey-file <path>    Path to a public SSH key file (.pub)
  --generate-key          Generate a new ed25519 keypair, install .pub, print private key once
  --ref <branch-or-tag>   Git branch or tag to download awg-master-mikrotik.py from (default: main)
  --repo <owner/repo>     GitHub repository (default: RomikB/awg-tunnels)
  --local-master <path>   Install awg-master-mikrotik from a local file instead of downloading
  --print-routeros-setup  Print RouterOS CLI commands and exit (without modifying Gentoo)
  --skip-mikrotik         Skip interactive MikroTik configuration
  -h, --help              Show this help message
EOF
}

require_cmd() {
    command -v "$1" >/dev/null 2>&1 || die "Required command not found: $1"
}

parse_args() {
    while [ "$#" -gt 0 ]; do
        case "$1" in
            --user) [ "$#" -ge 2 ] || die "--user requires a value"; TARGET_USER="$2"; shift 2 ;;
            --pubkey) [ "$#" -ge 2 ] || die "--pubkey requires a value"; PUBKEY="$2"; shift 2 ;;
            --pubkey-file) [ "$#" -ge 2 ] || die "--pubkey-file requires a value"; PUBKEY_FILE="$2"; shift 2 ;;
            --generate-key) GENERATE_KEY=1; shift ;;
            --ref) [ "$#" -ge 2 ] || die "--ref requires a value"; REF="$2"; shift 2 ;;
            --repo) [ "$#" -ge 2 ] || die "--repo requires a value"; REPO="$2"; shift 2 ;;
            --local-master) [ "$#" -ge 2 ] || die "--local-master requires a value"; LOCAL_MASTER="$2"; shift 2 ;;
            --print-routeros-setup) PRINT_ROUTEROS_ONLY=1; shift ;;
            --skip-mikrotik) SKIP_MIKROTIK=1; shift ;;
            -h|--help) usage; exit 0 ;;
            *) die "Unknown option: $1 (use --help for usage)" ;;
        esac
    done
}

generate_random_password() {
    python3 - <<'PY'
import secrets, string
alphabet = string.ascii_letters + string.digits
print("".join(secrets.choice(alphabet) for _ in range(32)))
PY
}

print_routeros_commands() {
    local relay_ip="${1:-<GENTOO_LAN_IP>}"
    local api_user="${2:-awg-agent}"
    local api_pass="${3:-<RANDOM_PASSWORD>}"
    local http_port="${4:-80}"

    cat <<EOF
# RouterOS v7 REST API setup for awg-tunnels relay (${relay_ip})
# Run in MikroTik Terminal / WinBox (adjust address= if needed):
:if ([/ip/service/get www disabled]) do={ :error "awg-tunnels: www (REST API) is disabled on MikroTik; enable it first to continue" } else={ :put "awg-tunnels: www (REST API) is enabled" };
:if ([:len [/user/group/find name="${api_user}"]] = 0) do={ /user/group/add name="${api_user}" policy=api,rest-api,read,write,test comment="awg-tunnels relay" } else={ /user/group/set [find name="${api_user}"] policy=api,rest-api,read,write,test };
:if ([:len [/user/find name="${api_user}"]] = 0) do={ /user/add name="${api_user}" group="${api_user}" address="${relay_ip}" password="${api_pass}" comment="awg-tunnels relay" } else={ /user/set [find name="${api_user}"] group="${api_user}" address="${relay_ip}" password="${api_pass}" disabled=no };
EOF
}

check_preflight() {
    [ "$(id -u)" -eq 0 ] || die "This script must be run as root."

    if [[ ! "$TARGET_USER" =~ ^[a-z_][a-z0-9_-]{0,31}$ ]]; then
        die "Invalid username '$TARGET_USER'."
    fi

    local key_modes=0
    [ -n "$PUBKEY" ] && key_modes=$((key_modes + 1))
    [ -n "$PUBKEY_FILE" ] && key_modes=$((key_modes + 1))
    [ "$GENERATE_KEY" -eq 1 ] && key_modes=$((key_modes + 1))
    [ "$key_modes" -le 1 ] || die "Specify at most one of --pubkey, --pubkey-file, or --generate-key."

    if [ -r /etc/os-release ]; then
        # shellcheck disable=SC1091
        . /etc/os-release
        if [ "${ID:-}" != "gentoo" ]; then
            warn "This script targets Gentoo Linux; detected '${PRETTY_NAME:-unknown}'. Proceeding anyway."
        fi
    else
        warn "/etc/os-release not found; cannot verify Gentoo OS."
    fi

    require_cmd useradd
    require_cmd passwd
    require_cmd getent
    require_cmd sudo
    require_cmd visudo
    require_cmd install
    require_cmd mktemp
    require_cmd su
    require_cmd python3

    python3 -c 'import sys; raise SystemExit(0 if sys.version_info >= (3, 12) else 1)' \
        || die "Python 3.12+ is required (found: $(python3 --version 2>&1))."

    if [ -z "$LOCAL_MASTER" ]; then
        if ! command -v curl >/dev/null 2>&1 && ! command -v wget >/dev/null 2>&1; then
            die "Either 'curl' or 'wget' is required to download awg-master-mikrotik.py."
        fi
    elif [ ! -f "$LOCAL_MASTER" ]; then
        die "Local master script not found: $LOCAL_MASTER"
    fi

    if [ "$GENERATE_KEY" -eq 1 ]; then
        require_cmd ssh-keygen
    fi

    if [ "$SKIP_MIKROTIK" -eq 0 ]; then
        require_cmd ssh
    fi

    if [ -r /etc/sudoers ] && ! grep -Eq '^[#@]includedir[[:space:]]+/etc/sudoers\.d' /etc/sudoers; then
        warn "/etc/sudoers does not appear to include /etc/sudoers.d; ensure '@includedir /etc/sudoers.d' is enabled."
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
        ssh-*|ecdsa-sha2-*|sk-ssh-*|sk-ecdsa-*) return 0 ;;
        *) die "Invalid public SSH key format." ;;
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
    log "Generating ed25519 SSH keypair..."
    ssh-keygen -t ed25519 -N "" -C "awg-tunnels:${TARGET_USER}@$(hostname)" -f "$key_path" >/dev/null
    local pub_key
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

    [ -r /dev/tty ] || die "No SSH key option provided and /dev/tty is unavailable."
    printf '\nSSH access setup for user "%s":\n' "$TARGET_USER" >/dev/tty
    printf '  1) Paste an existing public SSH key\n' >/dev/tty
    printf '  2) Generate a new ed25519 keypair on this host (prints private key once)\n' >/dev/tty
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
        2) generate_and_install_keypair ;;
        3) log "Skipping SSH key setup." ;;
        *) die "Invalid choice: '$choice'" ;;
    esac
}

install_master_script() {
    local raw_staged="${TMP_DIR}/awg-master-mikrotik.raw"
    local staged="${TMP_DIR}/awg-master-mikrotik.py"

    if [ -n "$LOCAL_MASTER" ]; then
        log "Installing MikroTik master script from local file: ${LOCAL_MASTER}"
        cp "$LOCAL_MASTER" "$raw_staged"
    else
        local url="https://raw.githubusercontent.com/${REPO}/${REF}/scripts/awg-master-mikrotik.py"
        log "Downloading MikroTik master script from ${url}..."
        if command -v curl >/dev/null 2>&1; then
            curl -fsSL "$url" -o "$raw_staged"
        else
            wget -qO "$raw_staged" "$url"
        fi
    fi

    [ -s "$raw_staged" ] || die "Downloaded script is empty."
    tr -d '\r' < "$raw_staged" > "$staged"

    local first_line=""
    IFS= read -r first_line < "$staged" || true
    [[ "$first_line" == \#!*python3* ]] || die "Script does not start with a python3 shebang."

    python3 -m py_compile "$staged" || die "Script failed python3 syntax check."

    install -o root -g root -m 0700 "$staged" "$MT_MASTER_PATH"
    log "Installed ${MT_MASTER_PATH} (root:root, 0700)."
}

configure_sudoers() {
    local staged_sudoers="${TMP_DIR}/sudoers"
    local allowed_cmds="$MT_MASTER_PATH"

    if [ -x "$LINUX_MASTER_PATH" ] || ( [ -r "$SUDOERS_PATH" ] && grep -q "$LINUX_MASTER_PATH" "$SUDOERS_PATH" ); then
        allowed_cmds="${LINUX_MASTER_PATH}, ${MT_MASTER_PATH}"
        log "Preserving existing ${LINUX_MASTER_PATH} permission in ${SUDOERS_PATH}."
    fi

    cat > "$staged_sudoers" <<EOF
# Managed by awg-tunnels init-mikrotik.sh
${TARGET_USER} ALL=(root) NOPASSWD: ${allowed_cmds}
EOF

    visudo -cf "$staged_sudoers" >/dev/null || die "visudo validation failed."
    install -o root -g root -m 0440 "$staged_sudoers" "$SUDOERS_PATH"
    log "Configured passwordless sudo at ${SUDOERS_PATH} (mode 0440)."
}

detect_local_ip_for() {
    local target="$1"
    if command -v ip >/dev/null 2>&1; then
        ip -4 route get "$target" 2>/dev/null | awk '{for(i=1;i<=NF;i++) if($i=="src"){print $(i+1); exit}}' || true
    fi
}

setup_mikrotik_interactive() {
    if [ "$SKIP_MIKROTIK" -eq 1 ]; then
        log "Skipping MikroTik interactive setup (--skip-mikrotik)."
        return 0
    fi
    if [ ! -r /dev/tty ]; then
        warn "/dev/tty unavailable; skipping interactive MikroTik setup."
        return 0
    fi

    printf '\n=== MikroTik RouterOS v7 setup (plain HTTP REST API) ===\n' >/dev/tty
    printf 'MikroTik LAN IP or hostname: ' >/dev/tty
    local mt_host=""
    IFS= read -r mt_host </dev/tty
    mt_host="$(printf '%s' "$mt_host" | tr -d '[:space:]')"
    [ -n "$mt_host" ] || die "MikroTik host is required."

    printf 'MikroTik REST HTTP port [80]: ' >/dev/tty
    local mt_http_port=""
    IFS= read -r mt_http_port </dev/tty
    mt_http_port="${mt_http_port:-80}"
    [[ "$mt_http_port" =~ ^[0-9]+$ ]] && [ "$mt_http_port" -ge 1 ] && [ "$mt_http_port" -le 65535 ] \
        || die "Invalid HTTP port: '$mt_http_port'"

    local detected_ip=""
    detected_ip="$(detect_local_ip_for "$mt_host" | tr -d '[:space:]')"
    printf 'This Gentoo host IP (allowed on MikroTik)%s: ' "${detected_ip:+ [${detected_ip}]}" >/dev/tty
    local relay_ip=""
    IFS= read -r relay_ip </dev/tty
    relay_ip="${relay_ip:-$detected_ip}"
    relay_ip="$(printf '%s' "$relay_ip" | tr -d '[:space:]')"
    [ -n "$relay_ip" ] || die "Gentoo host IP is required to restrict MikroTik access."

    local api_user="$TARGET_USER"
    local api_pass
    api_pass="$(generate_random_password)"

    printf 'Configure MikroTik automatically via SSH now? [Y/n]: ' >/dev/tty
    local do_ssh=""
    IFS= read -r do_ssh </dev/tty
    if [[ "${do_ssh:-y}" =~ ^[Yy]$ ]]; then
        printf 'MikroTik admin username [admin]: ' >/dev/tty
        local admin_user=""
        IFS= read -r admin_user </dev/tty
        admin_user="${admin_user:-admin}"

        printf 'MikroTik SSH port [22]: ' >/dev/tty
        local mt_ssh_port=""
        IFS= read -r mt_ssh_port </dev/tty
        mt_ssh_port="${mt_ssh_port:-22}"
        [[ "$mt_ssh_port" =~ ^[0-9]+$ ]] && [ "$mt_ssh_port" -ge 1 ] && [ "$mt_ssh_port" -le 65535 ] \
            || die "Invalid SSH port: '$mt_ssh_port'"

        local ros_script
        ros_script="$(print_routeros_commands "$relay_ip" "$api_user" "$api_pass" "$mt_http_port")"
        local one_line_cmd=""
        one_line_cmd="$(printf '%s\n' "$ros_script" | grep -v '^[[:space:]]*#' | tr '\n' ' ')"

        log "Connecting to ${admin_user}@${mt_host}:${mt_ssh_port} via SSH (admin password is NOT stored)..."
        ssh -p "$mt_ssh_port" -o StrictHostKeyChecking=accept-new "${admin_user}@${mt_host}" "$one_line_cmd" \
            || die "SSH configuration on MikroTik failed."
    else
        printf '\nRun these commands on your MikroTik manually:\n\n' >/dev/tty
        print_routeros_commands "$relay_ip" "$api_user" "$api_pass" "$mt_http_port" >/dev/tty
        printf '\nPress Enter after applying commands on MikroTik...' >/dev/tty
        IFS= read -r _ </dev/tty || true
    fi

    install -d -o root -g root -m 0700 "$STATE_DIR"
    local staged_cfg="${TMP_DIR}/mikrotik.conf"
    cat > "$staged_cfg" <<EOF
[mikrotik]
host = ${mt_host}
port = ${mt_http_port}
scheme = http
user = ${api_user}
password = ${api_pass}
timeout = 15
EOF
    install -o root -g root -m 0600 "$staged_cfg" "$MT_CONFIG_PATH"
    log "Saved MikroTik config at ${MT_CONFIG_PATH} (root:root, 0600)."
}

self_check() {
    log "Running post-install self-check..."
    local ver_out
    ver_out="$(su -s /bin/bash "$TARGET_USER" -c "sudo -n ${MT_MASTER_PATH} --version")"
    log "Script check passed: ${ver_out}"

    if [ -s "$MT_CONFIG_PATH" ]; then
        local info_out=""
        if info_out="$(su -s /bin/bash "$TARGET_USER" -c "sudo -n ${MT_MASTER_PATH} info --json")"; then
            log "MikroTik REST API check passed: ${info_out}"
        else
            warn "MikroTik REST API check failed: ${info_out}"
            warn "Verify /ip/service/www is enabled and allows this host IP, then test: sudo ${MT_MASTER_PATH} info --json"
        fi
    fi
}

print_summary() {
    cat <<EOF

Initialization complete (Gentoo MikroTik relay)!
  Service user : ${TARGET_USER}
  Master script: ${MT_MASTER_PATH} (root:root, 0700)
  Sudoers file : ${SUDOERS_PATH} (root:root, 0440)
  MikroTik cfg : ${MT_CONFIG_PATH} (root:root, 0600)

In AwgTunnels client:
  - Create a server with Backend = "MikroTik (via Linux relay)"
  - Set SSH host to this Gentoo server's address
  - Set IPv4/IPv6/Domain to the MikroTik router's public external address
EOF
}

main() {
    parse_args "$@"
    if [ "$PRINT_ROUTEROS_ONLY" -eq 1 ]; then
        print_routeros_commands
        exit 0
    fi
    check_preflight
    TMP_DIR="$(mktemp -d)"
    ensure_user
    setup_ssh_key
    install_master_script
    configure_sudoers
    setup_mikrotik_interactive
    self_check
    print_summary
}

main "$@"
