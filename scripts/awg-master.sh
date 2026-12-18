#!/usr/bin/env bash
set -euo pipefail

readonly SCRIPT_VERSION="0.2.0"
readonly WG_DIR="/etc/wireguard"
readonly WG_PRIV_KEY="${WG_DIR}/server.key"
readonly WG_PUB_KEY="${WG_DIR}/server.pub"

if [ "$(id -u)" -ne 0 ]; then
    echo "Error: awg-master must be run as root (via sudo)." >&2
    exit 1
fi

usage() {
    cat <<'EOF'
Usage: sudo awg-master <command> [args...]

Commands:
  status             Show health status and execution context
  ping               Verify root/sudo execution (alias for status)
  info [--json]      Print host OS, kernel, tool availability, and WG public key
  wg key-ensure [--json]
                     Ensure server WireGuard private/public keypair exists and return public key
  -v, --version      Print script version
  -h, --help         Show this help message
EOF
}

json_escape() {
    local s="${1:-}"
    s="${s//\\/\\\\}"
    s="${s//\"/\\\"}"
    s="${s//$'\n'/\\n}"
    s="${s//$'\r'/\\r}"
    s="${s//$'\t'/\\t}"
    printf '%s' "$s"
}

has_cmd() {
    if command -v "$1" >/dev/null 2>&1; then
        printf 'true'
    else
        printf 'false'
    fi
}

get_os_name() {
    if [ -r /etc/os-release ]; then
        local pretty=""
        # shellcheck disable=SC1091
        pretty="$(. /etc/os-release && printf '%s' "${PRETTY_NAME:-unknown}")"
        printf '%s' "$pretty"
    else
        printf 'unknown'
    fi
}

get_existing_wg_pubkey() {
    if command -v wg >/dev/null 2>&1 && [ -s "$WG_PRIV_KEY" ]; then
        wg pubkey < "$WG_PRIV_KEY" 2>/dev/null || true
    elif [ -s "$WG_PUB_KEY" ]; then
        tr -d '\r\n' < "$WG_PUB_KEY" 2>/dev/null || true
    fi
}

cmd_info() {
    local json_mode=0
    while [ "$#" -gt 0 ]; do
        case "$1" in
            --json)
                json_mode=1
                shift
                ;;
            *)
                if [ "$json_mode" -eq 1 ]; then
                    printf '{"ok":false,"error":"unknown option: %s"}\n' "$(json_escape "$1")"
                else
                    echo "Error: unknown option '$1'" >&2
                fi
                exit 1
                ;;
        esac
    done

    local host os_name kernel wg_ok wg_quick_ok awg_ok iperf3_ok pubkey
    host="$(hostname)"
    os_name="$(get_os_name)"
    kernel="$(uname -r)"
    wg_ok="$(has_cmd wg)"
    wg_quick_ok="$(has_cmd wg-quick)"
    awg_ok="$(has_cmd awg)"
    iperf3_ok="$(has_cmd iperf3)"
    pubkey="$(get_existing_wg_pubkey | tr -d '\r\n')"

    if [ "$json_mode" -eq 1 ]; then
        local pubkey_json="null"
        if [ -n "$pubkey" ]; then
            pubkey_json="\"$(json_escape "$pubkey")\""
        fi
        printf '{"ok":true,"version":"%s","hostname":"%s","os":"%s","kernel":"%s","tools":{"wg":%s,"wg_quick":%s,"awg":%s,"iperf3":%s},"wg_public_key":%s}\n' \
            "$(json_escape "$SCRIPT_VERSION")" \
            "$(json_escape "$host")" \
            "$(json_escape "$os_name")" \
            "$(json_escape "$kernel")" \
            "$wg_ok" \
            "$wg_quick_ok" \
            "$awg_ok" \
            "$iperf3_ok" \
            "$pubkey_json"
    else
        echo "version=${SCRIPT_VERSION}"
        echo "hostname=${host}"
        echo "os=${os_name}"
        echo "kernel=${kernel}"
        echo "wg=${wg_ok}"
        echo "wg_quick=${wg_quick_ok}"
        echo "awg=${awg_ok}"
        echo "iperf3=${iperf3_ok}"
        echo "wg_public_key=${pubkey:-none}"
    fi
}

cmd_wg() {
    local subcmd="${1:-}"
    shift || true

    case "$subcmd" in
        key-ensure)
            local json_mode=0
            while [ "$#" -gt 0 ]; do
                case "$1" in
                    --json)
                        json_mode=1
                        shift
                        ;;
                    *)
                        if [ "$json_mode" -eq 1 ]; then
                            printf '{"ok":false,"error":"unknown option: %s"}\n' "$(json_escape "$1")"
                        else
                            echo "Error: unknown option '$1'" >&2
                        fi
                        exit 1
                        ;;
                esac
            done

            if ! command -v wg >/dev/null 2>&1; then
                if [ "$json_mode" -eq 1 ]; then
                    printf '{"ok":false,"error":"wireguard-tools (wg) is not installed"}\n'
                else
                    echo "Error: wireguard-tools (wg) is not installed" >&2
                fi
                exit 1
            fi

            install -d -o root -g root -m 0700 "$WG_DIR"

            local created=false
            if [ ! -s "$WG_PRIV_KEY" ]; then
                (umask 077 && wg genkey > "$WG_PRIV_KEY")
                chown root:root "$WG_PRIV_KEY"
                chmod 0600 "$WG_PRIV_KEY"
                created=true
            fi

            local pubkey
            pubkey="$(wg pubkey < "$WG_PRIV_KEY" | tr -d '\r\n')"
            printf '%s\n' "$pubkey" > "$WG_PUB_KEY"
            chown root:root "$WG_PUB_KEY"
            chmod 0644 "$WG_PUB_KEY"

            if [ "$json_mode" -eq 1 ]; then
                printf '{"ok":true,"created":%s,"public_key":"%s"}\n' \
                    "$created" \
                    "$(json_escape "$pubkey")"
            else
                echo "created=${created}"
                echo "public_key=${pubkey}"
            fi
            ;;
        *)
            echo "Error: unknown wg subcommand '${subcmd}'" >&2
            usage >&2
            exit 1
            ;;
    esac
}

cmd="${1:-status}"

case "$cmd" in
    -v|--version)
        echo "awg-master ${SCRIPT_VERSION}"
        ;;
    -h|--help)
        usage
        ;;
    status|ping)
        shift || true
        echo "awg-master OK"
        echo "version=${SCRIPT_VERSION}"
        echo "effective_user=$(whoami)"
        echo "sudo_user=${SUDO_USER:-none}"
        echo "hostname=$(hostname)"
        if [ "$#" -gt 0 ]; then
            echo "args=$*"
        fi
        ;;
    info)
        shift || true
        cmd_info "$@"
        ;;
    wg)
        shift || true
        cmd_wg "$@"
        ;;
    *)
        echo "Error: unknown command '$cmd'" >&2
        usage >&2
        exit 1
        ;;
esac
