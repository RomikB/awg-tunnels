#!/usr/bin/env bash
set -euo pipefail

readonly SCRIPT_VERSION="0.9.2"
readonly SELF_PATH="/usr/local/sbin/awg-master"
readonly DEFAULT_REPO="RomikB/awg-tunnels"
readonly DEFAULT_REF="main"
readonly WG_DIR="/etc/wireguard"
readonly WG_PRIV_KEY="${WG_DIR}/server.key"
readonly WG_PUB_KEY="${WG_DIR}/server.pub"
readonly AWG_DIR="/etc/amnezia/amneziawg"
readonly AWG_PRIV_KEY="${AWG_DIR}/server.key"
readonly AWG_PUB_KEY="${AWG_DIR}/server.pub"
readonly STATE_DIR="/etc/awg-tunnels"
readonly ROUTING_CONF="${STATE_DIR}/routing.conf"
readonly SYSCTL_CONF="/etc/sysctl.d/99-awg-tunnels.conf"
readonly ROUTING_SERVICE="/etc/systemd/system/awg-routing.service"
readonly NFT_TABLE="awg_tunnels"
readonly RETURN_TABLE=190
readonly RETURN_PRIO=10050
readonly FORWARD_PRIO_MIN=10100
readonly FORWARD_PRIO_MAX=10999
readonly FORWARD_TABLE_MIN=200
readonly FORWARD_TABLE_MAX=299

if [ "$(id -u)" -ne 0 ]; then
    echo "Error: awg-master must be run as root (via sudo)." >&2
    exit 1
fi

usage() {
    cat <<'EOF'
Usage: sudo awg-master <command> [args...]

Commands:
  status                 Show health status and execution context
  ping --target <ip> [--count <n>] [--timeout <sec>] [--json]
                         Ping an IPv4 or IPv6 address and return RTT/loss
  info [--json]          Print host OS, kernel, tool availability, and WG public key
  self-update [--ref <ref>] [--repo <owner/repo>] [--json]
                         Download, validate (bash -n), and replace /usr/local/sbin/awg-master
  wg key-ensure [--json] Ensure server WireGuard keypair exists and return public key
  wg create [options]    Create /etc/wireguard/<iface>.conf, bring up & enable wg-quick@<iface>
                         Supports --transit and optional --peer-pubkey (two-phase setup with wg set-peer)
  wg set-peer [options]  Replace [Peer] section on an existing WireGuard interface (live wg syncconf)
  wg set-transit --iface <name> --enabled true|false [--peer-ipv4 <cidr>] [--peer-ipv6 <cidr>] [--json]
                         Toggle transit mode on an existing WireGuard interface
  wg ingress-sync --iface <name> --ipv4 <gw/24> --ipv6 <gw/64> --listen-port <port> [--peers-b64 <b64>|--peers-stdin] [--json]
                         Create or live-sync (wg syncconf) an ingress WireGuard hub interface
  wg delete --iface <name> [--json]
                         Bring down, disable, and delete WireGuard interface config
  wg status [--json]     Return live status of all WireGuard interfaces (no private keys)
  awg key-ensure [--json]
                         Ensure server AmneziaWG keypair exists and return public key
  awg ingress-sync --iface <name> --ipv4 <gw/24> --ipv6 <gw/64> --listen-port <port> --s1 <n> --s2 <n> --s3 <n> --s4 <n> --h1 <val> --h2 <val> --h3 <val> --h4 <val> [--jc <n> --jmin <n> --jmax <n>] [--header-protection-key <b64>] [--random-trailers on|off] [--disable-cookies on|off] [--content-padding-addition <uint|min-max>] [options]
                         Create or live-sync (awg syncconf) an ingress AmneziaWG hub interface
  awg delete --iface <name> [--json]
                         Bring down, disable, and delete AmneziaWG interface config
  awg status [--json]    Return live status of all AmneziaWG interfaces (no private keys)
  route sync [--manifest-b64 <b64>] [--json]
                         Apply declarative L3 PBR/NAT routing manifest and persist via systemd
  route apply [--json]   Re-apply persisted /etc/awg-tunnels/routing.conf (soft mode for boot)
  route status [--json]  Show routing state, ip_forward, nftables table, and UFW/IPv6 warnings
  route clear [--json]   Remove awg-tunnels ip rules, tables, nftables table, and systemd unit
  iperf3-server --bind <ip> [--port <port>] [--timeout <sec>] [--json]
                         Start detached one-shot iperf3 server bound to tunnel IP
  iperf3-client --target <ip> [--bind <ip>] [--port <port>] [options]
                         Run iperf3 client and return JSON output
  -v, --version          Print script version
  -h, --help             Show this help message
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

json_fail() {
    local json_mode="$1"
    local msg="$2"
    if [ "$json_mode" -eq 1 ]; then
        printf '{"ok":false,"error":"%s"}\n' "$(json_escape "$msg")"
    else
        echo "Error: $msg" >&2
    fi
    exit 1
}

has_cmd() {
    if command -v "$1" >/dev/null 2>&1; then
        printf 'true'
    else
        printf 'false'
    fi
}

validate_iface() {
    local iface="$1"
    [[ "$iface" =~ ^[a-zA-Z0-9_-]{1,15}$ ]]
}

is_uint() {
    [[ "$1" =~ ^[0-9]+$ ]]
}

validate_pubkey() {
    [[ "$1" =~ ^[A-Za-z0-9+/]{42,44}={0,2}$ ]]
}

is_ipv6_cidr() {
    [[ "$1" == *:*/* ]]
}

validate_cidr_v4() {
    local cidr="$1"
    [[ "$cidr" =~ ^([0-9]{1,3}\.){3}[0-9]{1,3}/([0-9]|[12][0-9]|3[0-2])$ ]] || return 1
    local ip="${cidr%/*}"
    local o1 o2 o3 o4
    IFS='.' read -r o1 o2 o3 o4 <<< "$ip"
    [ "$o1" -le 255 ] && [ "$o2" -le 255 ] && [ "$o3" -le 255 ] && [ "$o4" -le 255 ]
}

validate_cidr_v6() {
    local cidr="$1"
    [[ "$cidr" =~ ^[0-9a-fA-F:]+/([0-9]|[1-9][0-9]|1[01][0-9]|12[0-8])$ ]] || return 1
    [[ "$cidr" == *:*/* ]]
}

validate_cidr() {
    local cidr="$1"
    if [[ "$cidr" == *:* ]]; then
        validate_cidr_v6 "$cidr"
    else
        validate_cidr_v4 "$cidr"
    fi
}

validate_endpoint() {
    local ep="$1"
    [[ "$ep" =~ ^(\[[0-9a-fA-F:]+\]|[A-Za-z0-9.-]+):[0-9]{1,5}$ ]]
}

detect_default_wan_v4() {
    if ! command -v ip >/dev/null 2>&1; then
        return 0
    fi
    ip -4 route show default 2>/dev/null | awk '{for(i=1;i<=NF;i++) if($i=="dev"){print $(i+1); exit}}' || true
}

detect_default_wan_v6() {
    if ! command -v ip >/dev/null 2>&1; then
        return 0
    fi
    ip -6 route show default 2>/dev/null | awk '{for(i=1;i<=NF;i++) if($i=="dev"){print $(i+1); exit}}' || true
}

is_ufw_forward_drop() {
    command -v ufw >/dev/null 2>&1 || return 1
    [ -r /etc/default/ufw ] || return 1
    local status_out=""
    status_out="$(ufw status 2>/dev/null || true)"
    if ! printf '%s\n' "$status_out" | grep -q '^Status: active'; then
        return 1
    fi
    local policy=""
    policy="$(sed -n 's/^DEFAULT_FORWARD_POLICY="\?\([A-Za-z]*\)"\?.*/\1/p' /etc/default/ufw | head -n 1 || true)"
    [ -n "$policy" ] && [ "$policy" != "ACCEPT" ]
}

json_string_array() {
    local out="["
    local first=1
    local item
    for item in "$@"; do
        if [ "$first" -eq 0 ]; then
            out+=","
        fi
        first=0
        out+="\"$(json_escape "$item")\""
    done
    out+="]"
    printf '%s' "$out"
}

json_nullable_string() {
    local val="${1:-}"
    if [ -n "$val" ]; then
        printf '"%s"' "$(json_escape "$val")"
    else
        printf 'null'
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

ensure_wg_key_files() {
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

    ENSURED_CREATED="$created"
    ENSURED_PUBKEY="$pubkey"
}

get_existing_awg_pubkey() {
    if command -v awg >/dev/null 2>&1 && [ -s "$AWG_PRIV_KEY" ]; then
        awg pubkey < "$AWG_PRIV_KEY" 2>/dev/null || true
    elif [ -s "$AWG_PUB_KEY" ]; then
        tr -d '\r\n' < "$AWG_PUB_KEY" 2>/dev/null || true
    fi
}

ensure_awg_key_files() {
    install -d -o root -g root -m 0700 "$AWG_DIR"
    local created=false
    if [ ! -s "$AWG_PRIV_KEY" ]; then
        (umask 077 && awg genkey > "$AWG_PRIV_KEY")
        chown root:root "$AWG_PRIV_KEY"
        chmod 0600 "$AWG_PRIV_KEY"
        created=true
    fi

    local pubkey
    pubkey="$(awg pubkey < "$AWG_PRIV_KEY" | tr -d '\r\n')"
    printf '%s\n' "$pubkey" > "$AWG_PUB_KEY"
    chown root:root "$AWG_PUB_KEY"
    chmod 0644 "$AWG_PUB_KEY"

    ENSURED_CREATED="$created"
    ENSURED_PUBKEY="$pubkey"
}

get_interface_section_normalized() {
    local conf="$1"
    awk '
        {
            line = $0
            sub(/\r$/, "", line)
            trimmed = line
            gsub(/^[[:space:]]+|[[:space:]]+$/, "", trimmed)
            if (trimmed == "[Peer]") exit
            if (trimmed == "" || trimmed ~ /^#/) next
            if (trimmed == "[Interface]") {
                print "[Interface]"
                next
            }
            gsub(/[[:space:]]*=[[:space:]]*/, "=", trimmed)
            print trimmed
        }
    ' "$conf" | LC_ALL=C sort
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
                json_fail "$json_mode" "unknown option: $1"
                ;;
        esac
    done

    local host os_name kernel wg_ok wg_quick_ok awg_ok awg_quick_ok iperf3_ok nft_ok ip_ok pubkey awg_pubkey awg_ver wan_v4 wan_v6
    host="$(hostname)"
    os_name="$(get_os_name)"
    kernel="$(uname -r)"
    wg_ok="$(has_cmd wg)"
    wg_quick_ok="$(has_cmd wg-quick)"
    awg_ok="$(has_cmd awg)"
    awg_quick_ok="$(has_cmd awg-quick)"
    iperf3_ok="$(has_cmd iperf3)"
    nft_ok="$(has_cmd nft)"
    ip_ok="$(has_cmd ip)"
    pubkey="$(get_existing_wg_pubkey | tr -d '\r\n')"
    awg_pubkey="$(get_existing_awg_pubkey | tr -d '\r\n')"
    awg_ver=""
    if [ "$awg_ok" == "true" ]; then
        awg_ver="$(awg --version 2>/dev/null | head -n 1 | tr -d '\r\n' || true)"
    fi
    wan_v4="$(detect_default_wan_v4 | tr -d '\r\n')"
    wan_v6="$(detect_default_wan_v6 | tr -d '\r\n')"

    if [ "$json_mode" -eq 1 ]; then
        local pubkey_json awg_pubkey_json awg_ver_json wan_v4_json wan_v6_json
        pubkey_json="$(json_nullable_string "$pubkey")"
        awg_pubkey_json="$(json_nullable_string "$awg_pubkey")"
        awg_ver_json="$(json_nullable_string "$awg_ver")"
        wan_v4_json="$(json_nullable_string "$wan_v4")"
        wan_v6_json="$(json_nullable_string "$wan_v6")"
        printf '{"ok":true,"version":"%s","hostname":"%s","os":"%s","kernel":"%s","tools":{"wg":%s,"wg_quick":%s,"awg":%s,"awg_quick":%s,"iperf3":%s,"nft":%s,"ip":%s},"wg_public_key":%s,"awg_public_key":%s,"awg_version":%s,"default_wan_v4":%s,"default_wan_v6":%s}\n' \
            "$(json_escape "$SCRIPT_VERSION")" \
            "$(json_escape "$host")" \
            "$(json_escape "$os_name")" \
            "$(json_escape "$kernel")" \
            "$wg_ok" \
            "$wg_quick_ok" \
            "$awg_ok" \
            "$awg_quick_ok" \
            "$iperf3_ok" \
            "$nft_ok" \
            "$ip_ok" \
            "$pubkey_json" \
            "$awg_pubkey_json" \
            "$awg_ver_json" \
            "$wan_v4_json" \
            "$wan_v6_json"
    else
        echo "version=${SCRIPT_VERSION}"
        echo "hostname=${host}"
        echo "os=${os_name}"
        echo "kernel=${kernel}"
        echo "wg=${wg_ok}"
        echo "wg_quick=${wg_quick_ok}"
        echo "awg=${awg_ok}"
        echo "awg_quick=${awg_quick_ok}"
        echo "iperf3=${iperf3_ok}"
        echo "nft=${nft_ok}"
        echo "ip=${ip_ok}"
        echo "wg_public_key=${pubkey:-none}"
        echo "awg_public_key=${awg_pubkey:-none}"
        echo "awg_version=${awg_ver:-none}"
        echo "default_wan_v4=${wan_v4:-none}"
        echo "default_wan_v6=${wan_v6:-none}"
    fi
}

cmd_self_update() {
    local repo="$DEFAULT_REPO"
    local ref="$DEFAULT_REF"
    local json_mode=0

    while [ "$#" -gt 0 ]; do
        case "$1" in
            --repo)
                [ "$#" -ge 2 ] || json_fail "$json_mode" "--repo requires a value"
                repo="$2"
                shift 2
                ;;
            --ref)
                [ "$#" -ge 2 ] || json_fail "$json_mode" "--ref requires a value"
                ref="$2"
                shift 2
                ;;
            --json)
                json_mode=1
                shift
                ;;
            *)
                json_fail "$json_mode" "unknown option: $1"
                ;;
        esac
    done

    if [[ ! "$repo" =~ ^[A-Za-z0-9._-]+/[A-Za-z0-9._-]+$ ]]; then
        json_fail "$json_mode" "invalid repository format: $repo"
    fi
    if [[ ! "$ref" =~ ^[A-Za-z0-9._/-]+$ ]] || [[ "$ref" == *".."* ]]; then
        json_fail "$json_mode" "invalid git ref: $ref"
    fi

    local tmp_dir
    tmp_dir="$(mktemp -d)"
    # shellcheck disable=SC2064
    trap "rm -rf '$tmp_dir'" RETURN

    local raw_file="${tmp_dir}/awg-master.raw"
    local staged="${tmp_dir}/awg-master.sh"
    local url="https://raw.githubusercontent.com/${repo}/${ref}/scripts/awg-master.sh"

    if command -v curl >/dev/null 2>&1; then
        curl -fsSL "$url" -o "$raw_file" || json_fail "$json_mode" "failed to download ${url}"
    elif command -v wget >/dev/null 2>&1; then
        wget -qO "$raw_file" "$url" || json_fail "$json_mode" "failed to download ${url}"
    else
        json_fail "$json_mode" "neither curl nor wget is installed"
    fi

    [ -s "$raw_file" ] || json_fail "$json_mode" "downloaded script is empty"
    tr -d '\r' < "$raw_file" > "$staged"

    local first_line=""
    IFS= read -r first_line < "$staged" || true
    [[ "$first_line" == \#!* ]] || json_fail "$json_mode" "downloaded script does not start with a shebang (#!)"

    bash -n "$staged" >/dev/null 2>&1 || json_fail "$json_mode" "downloaded script failed bash syntax check"

    local new_version=""
    new_version="$(sed -n 's/^readonly SCRIPT_VERSION="\([^"]*\)".*/\1/p' "$staged" | head -n 1)"
    [ -n "$new_version" ] || new_version="unknown"

    install -o root -g root -m 0700 "$staged" "$SELF_PATH"

    if [ "$json_mode" -eq 1 ]; then
        printf '{"ok":true,"previous_version":"%s","new_version":"%s"}\n' \
            "$(json_escape "$SCRIPT_VERSION")" \
            "$(json_escape "$new_version")"
    else
        echo "updated ${SCRIPT_VERSION} -> ${new_version}"
    fi
}

cmd_wg_key_ensure() {
    local json_mode=0
    while [ "$#" -gt 0 ]; do
        case "$1" in
            --json)
                json_mode=1
                shift
                ;;
            *)
                json_fail "$json_mode" "unknown option: $1"
                ;;
        esac
    done

    command -v wg >/dev/null 2>&1 || json_fail "$json_mode" "wireguard-tools (wg) is not installed"

    ENSURED_CREATED=false
    ENSURED_PUBKEY=""
    ensure_wg_key_files

    if [ "$json_mode" -eq 1 ]; then
        printf '{"ok":true,"created":%s,"public_key":"%s"}\n' \
            "$ENSURED_CREATED" \
            "$(json_escape "$ENSURED_PUBKEY")"
    else
        echo "created=${ENSURED_CREATED}"
        echo "public_key=${ENSURED_PUBKEY}"
    fi
}

cmd_wg_create() {
    local iface="" ipv4="" ipv6="" peer_pubkey="" peer_ipv4="" peer_ipv6=""
    local listen_port="" endpoint="" keepalive="25" transit=0 force=0 json_mode=0

    while [ "$#" -gt 0 ]; do
        case "$1" in
            --iface)
                [ "$#" -ge 2 ] || json_fail "$json_mode" "--iface requires a value"
                iface="$2"; shift 2 ;;
            --ipv4)
                [ "$#" -ge 2 ] || json_fail "$json_mode" "--ipv4 requires a value"
                ipv4="$2"; shift 2 ;;
            --ipv6)
                [ "$#" -ge 2 ] || json_fail "$json_mode" "--ipv6 requires a value"
                ipv6="$2"; shift 2 ;;
            --peer-pubkey)
                [ "$#" -ge 2 ] || json_fail "$json_mode" "--peer-pubkey requires a value"
                peer_pubkey="$2"; shift 2 ;;
            --peer-ipv4)
                [ "$#" -ge 2 ] || json_fail "$json_mode" "--peer-ipv4 requires a value"
                peer_ipv4="$2"; shift 2 ;;
            --peer-ipv6)
                [ "$#" -ge 2 ] || json_fail "$json_mode" "--peer-ipv6 requires a value"
                peer_ipv6="$2"; shift 2 ;;
            --listen-port)
                [ "$#" -ge 2 ] || json_fail "$json_mode" "--listen-port requires a value"
                listen_port="$2"; shift 2 ;;
            --endpoint)
                [ "$#" -ge 2 ] || json_fail "$json_mode" "--endpoint requires a value"
                endpoint="$2"; shift 2 ;;
            --keepalive)
                [ "$#" -ge 2 ] || json_fail "$json_mode" "--keepalive requires a value"
                keepalive="$2"; shift 2 ;;
            --transit)
                transit=1; shift ;;
            --force)
                force=1; shift ;;
            --json)
                json_mode=1; shift ;;
            *)
                json_fail "$json_mode" "unknown option: $1" ;;
        esac
    done

    command -v wg >/dev/null 2>&1 && command -v wg-quick >/dev/null 2>&1 \
        || json_fail "$json_mode" "wireguard-tools (wg/wg-quick) is not installed"

    validate_iface "$iface" || json_fail "$json_mode" "invalid interface name: '$iface'"
    [ -n "$ipv4" ] || json_fail "$json_mode" "--ipv4 is required"
    [ -n "$ipv6" ] || json_fail "$json_mode" "--ipv6 is required"
    if [ -n "$peer_pubkey" ]; then
        validate_pubkey "$peer_pubkey" || json_fail "$json_mode" "invalid --peer-pubkey"
        if [ "$transit" -eq 0 ]; then
            [ -n "$peer_ipv4" ] || json_fail "$json_mode" "--peer-ipv4 is required"
            [ -n "$peer_ipv6" ] || json_fail "$json_mode" "--peer-ipv6 is required"
        fi
    fi

    if [ -n "$listen_port" ]; then
        if ! is_uint "$listen_port" || [ "$listen_port" -lt 1 ] || [ "$listen_port" -gt 65535 ]; then
            json_fail "$json_mode" "invalid listen port: '$listen_port'"
        fi
    fi

    if [ -n "$keepalive" ] && ! is_uint "$keepalive"; then
        json_fail "$json_mode" "invalid keepalive: '$keepalive'"
    fi

    ENSURED_CREATED=false
    ENSURED_PUBKEY=""
    ensure_wg_key_files

    local priv_key
    priv_key="$(tr -d '\r\n' < "$WG_PRIV_KEY")"
    [ -n "$priv_key" ] || json_fail "$json_mode" "server private key is empty"

    local conf_path="${WG_DIR}/${iface}.conf"
    if [ -e "$conf_path" ] && [ "$force" -ne 1 ]; then
        json_fail "$json_mode" "interface config already exists: ${conf_path}"
    fi

    if [ "$force" -eq 1 ] && [ -e "$conf_path" ]; then
        wg-quick down "$iface" >/dev/null 2>&1 || true
    fi

    local allowed_ips="0.0.0.0/0, ::/0"
    if [ "$transit" -eq 0 ]; then
        allowed_ips="${peer_ipv4}, ${peer_ipv6}"
    fi

    {
        echo "[Interface]"
        echo "PrivateKey = ${priv_key}"
        echo "Address = ${ipv4}, ${ipv6}"
        if [ -n "$listen_port" ]; then
            echo "ListenPort = ${listen_port}"
        fi
        if [ "$transit" -eq 1 ]; then
            echo "Table = off"
        fi
        if [ -n "$peer_pubkey" ]; then
            echo ""
            echo "[Peer]"
            echo "PublicKey = ${peer_pubkey}"
            echo "AllowedIPs = ${allowed_ips}"
            if [ -n "$endpoint" ]; then
                echo "Endpoint = ${endpoint}"
            fi
            if [ -n "$keepalive" ] && [ "$keepalive" -gt 0 ]; then
                echo "PersistentKeepalive = ${keepalive}"
            fi
        fi
    } > "$conf_path"
    chown root:root "$conf_path"
    chmod 0600 "$conf_path"

    local up_output=""
    if ! up_output="$(wg-quick up "$iface" 2>&1)"; then
        rm -f "$conf_path"
        json_fail "$json_mode" "wg-quick up ${iface} failed: ${up_output}"
    fi

    systemctl enable "wg-quick@${iface}" >/dev/null 2>&1 || true

    local actual_port=0
    actual_port="$(wg show "$iface" listen-port 2>/dev/null || echo "${listen_port:-0}")"
    is_uint "$actual_port" || actual_port=0

    local transit_json=false
    [ "$transit" -eq 1 ] && transit_json=true

    if [ "$json_mode" -eq 1 ]; then
        printf '{"ok":true,"iface":"%s","listen_port":%s,"public_key":"%s","transit":%s}\n' \
            "$(json_escape "$iface")" \
            "$actual_port" \
            "$(json_escape "$ENSURED_PUBKEY")" \
            "$transit_json"
    else
        echo "created=${iface}"
        echo "listen_port=${actual_port}"
        echo "public_key=${ENSURED_PUBKEY}"
        echo "transit=${transit_json}"
    fi
}

cmd_wg_set_peer() {
    local iface="" peer_pubkey="" peer_ipv4="" peer_ipv6="" endpoint="" keepalive="0" transit=0 json_mode=0

    while [ "$#" -gt 0 ]; do
        case "$1" in
            --iface)
                [ "$#" -ge 2 ] || json_fail "$json_mode" "--iface requires a value"
                iface="$2"; shift 2 ;;
            --peer-pubkey)
                [ "$#" -ge 2 ] || json_fail "$json_mode" "--peer-pubkey requires a value"
                peer_pubkey="$2"; shift 2 ;;
            --peer-ipv4)
                [ "$#" -ge 2 ] || json_fail "$json_mode" "--peer-ipv4 requires a value"
                peer_ipv4="$2"; shift 2 ;;
            --peer-ipv6)
                [ "$#" -ge 2 ] || json_fail "$json_mode" "--peer-ipv6 requires a value"
                peer_ipv6="$2"; shift 2 ;;
            --endpoint)
                [ "$#" -ge 2 ] || json_fail "$json_mode" "--endpoint requires a value"
                endpoint="$2"; shift 2 ;;
            --keepalive)
                [ "$#" -ge 2 ] || json_fail "$json_mode" "--keepalive requires a value"
                keepalive="$2"; shift 2 ;;
            --transit)
                transit=1; shift ;;
            --json)
                json_mode=1; shift ;;
            *)
                json_fail "$json_mode" "unknown option: $1" ;;
        esac
    done

    command -v wg >/dev/null 2>&1 && command -v wg-quick >/dev/null 2>&1 \
        || json_fail "$json_mode" "wireguard-tools (wg/wg-quick) is not installed"
    validate_iface "$iface" || json_fail "$json_mode" "invalid interface name: '$iface'"
    validate_pubkey "$peer_pubkey" || json_fail "$json_mode" "invalid or missing --peer-pubkey"
    if [ "$transit" -eq 0 ]; then
        validate_cidr_v4 "$peer_ipv4" || json_fail "$json_mode" "valid --peer-ipv4 is required"
        validate_cidr_v6 "$peer_ipv6" || json_fail "$json_mode" "valid --peer-ipv6 is required"
    fi
    if [ -n "$endpoint" ]; then
        validate_endpoint "$endpoint" || json_fail "$json_mode" "invalid --endpoint: '$endpoint'"
    fi
    if [ -n "$keepalive" ] && ! is_uint "$keepalive"; then
        json_fail "$json_mode" "invalid --keepalive: '$keepalive'"
    fi

    local conf_path="${WG_DIR}/${iface}.conf"
    [ -f "$conf_path" ] || json_fail "$json_mode" "interface config not found: ${conf_path}"

    local allowed_ips="0.0.0.0/0, ::/0"
    if [ "$transit" -eq 0 ]; then
        allowed_ips="${peer_ipv4}, ${peer_ipv6}"
    fi

    local tmp_dir
    tmp_dir="$(mktemp -d)"
    # shellcheck disable=SC2064
    trap "rm -rf '$tmp_dir'" RETURN

    local bak_conf="${tmp_dir}/bak.conf"
    local new_conf="${tmp_dir}/new.conf"
    cp -p "$conf_path" "$bak_conf"

    awk '
        {
            line = $0
            sub(/\r$/, "", line)
            trimmed = line
            gsub(/^[[:space:]]+|[[:space:]]+$/, "", trimmed)
            if (trimmed == "[Peer]") exit
            print line
        }
    ' "$bak_conf" > "$new_conf"

    {
        echo ""
        echo "[Peer]"
        echo "PublicKey = ${peer_pubkey}"
        echo "AllowedIPs = ${allowed_ips}"
        if [ -n "$endpoint" ]; then
            echo "Endpoint = ${endpoint}"
        fi
        if [ -n "$keepalive" ] && [ "$keepalive" -gt 0 ]; then
            echo "PersistentKeepalive = ${keepalive}"
        fi
    } >> "$new_conf"
    chmod 0600 "$new_conf"

    install -o root -g root -m 0600 "$new_conf" "$conf_path"

    local reloaded_live=false
    if command -v ip >/dev/null 2>&1 && ip link show dev "$iface" >/dev/null 2>&1; then
        local strip_file="${WG_DIR}/${iface}-stripped.conf"
        local sync_err=""
        # Keep stripped config inside /etc/wireguard/ so Ubuntu's AppArmor profile for `wg` can read it.
        if (umask 077 && wg-quick strip "$iface" > "$strip_file" 2>"${tmp_dir}/strip.err") && wg syncconf "$iface" "$strip_file" 2>"${tmp_dir}/sync.err"; then
            rm -f "$strip_file"
            reloaded_live=true
        else
            rm -f "$strip_file"
            sync_err="$(cat "${tmp_dir}/strip.err" "${tmp_dir}/sync.err" 2>/dev/null | tr '\r\n' ' ' || true)"
            install -o root -g root -m 0600 "$bak_conf" "$conf_path"
            json_fail "$json_mode" "wg syncconf ${iface} failed: ${sync_err}"
        fi
    else
        local up_output=""
        if ! up_output="$(wg-quick up "$iface" 2>&1)"; then
            install -o root -g root -m 0600 "$bak_conf" "$conf_path"
            json_fail "$json_mode" "wg-quick up ${iface} failed: ${up_output}"
        fi
    fi

    if [ "$json_mode" -eq 1 ]; then
        printf '{"ok":true,"iface":"%s","peer_public_key":"%s","reloaded_live":%s}\n' \
            "$(json_escape "$iface")" \
            "$(json_escape "$peer_pubkey")" \
            "$reloaded_live"
    else
        echo "iface=${iface}"
        echo "peer_public_key=${peer_pubkey}"
        echo "reloaded_live=${reloaded_live}"
    fi
}

cmd_wg_set_transit() {
    local iface="" enabled="" peer_ipv4="" peer_ipv6="" json_mode=0

    while [ "$#" -gt 0 ]; do
        case "$1" in
            --iface)
                [ "$#" -ge 2 ] || json_fail "$json_mode" "--iface requires a value"
                iface="$2"; shift 2 ;;
            --enabled)
                [ "$#" -ge 2 ] || json_fail "$json_mode" "--enabled requires a value"
                enabled="$2"; shift 2 ;;
            --peer-ipv4)
                [ "$#" -ge 2 ] || json_fail "$json_mode" "--peer-ipv4 requires a value"
                peer_ipv4="$2"; shift 2 ;;
            --peer-ipv6)
                [ "$#" -ge 2 ] || json_fail "$json_mode" "--peer-ipv6 requires a value"
                peer_ipv6="$2"; shift 2 ;;
            --json)
                json_mode=1; shift ;;
            *)
                json_fail "$json_mode" "unknown option: $1" ;;
        esac
    done

    command -v wg >/dev/null 2>&1 && command -v wg-quick >/dev/null 2>&1 \
        || json_fail "$json_mode" "wireguard-tools (wg/wg-quick) is not installed"
    validate_iface "$iface" || json_fail "$json_mode" "invalid interface name: '$iface'"
    [[ "$enabled" == "true" || "$enabled" == "false" ]] \
        || json_fail "$json_mode" "--enabled must be true or false"

    local conf_path="${WG_DIR}/${iface}.conf"
    [ -f "$conf_path" ] || json_fail "$json_mode" "interface config not found: ${conf_path}"

    local target_allowed="0.0.0.0/0, ::/0"
    if [ "$enabled" == "false" ]; then
        validate_cidr_v4 "$peer_ipv4" || json_fail "$json_mode" "valid --peer-ipv4 is required when disabling transit mode"
        validate_cidr_v6 "$peer_ipv6" || json_fail "$json_mode" "valid --peer-ipv6 is required when disabling transit mode"
        target_allowed="${peer_ipv4}, ${peer_ipv6}"
    fi

    local tmp_dir
    tmp_dir="$(mktemp -d)"
    # shellcheck disable=SC2064
    trap "rm -rf '$tmp_dir'" RETURN

    local new_conf="${tmp_dir}/new.conf"
    local bak_conf="${tmp_dir}/bak.conf"
    cp -p "$conf_path" "$bak_conf"

    awk -v enable_transit="$enabled" -v allowed_val="$target_allowed" '
        function flush_table() {
            if (section == "interface" && enable_transit == "true" && !wrote_table) {
                print "Table = off"
                wrote_table = 1
            }
        }
        function flush_allowed() {
            if (section == "peer" && !wrote_allowed) {
                print "AllowedIPs = " allowed_val
                wrote_allowed = 1
            }
        }
        {
            line = $0
            sub(/\r$/, "", line)
            trimmed = line
            gsub(/^[[:space:]]+|[[:space:]]+$/, "", trimmed)
            if (trimmed == "[Interface]") {
                flush_table()
                flush_allowed()
                section = "interface"
                wrote_table = 0
                wrote_allowed = 0
                print "[Interface]"
                next
            }
            if (trimmed == "[Peer]") {
                flush_table()
                flush_allowed()
                section = "peer"
                wrote_allowed = 0
                print "[Peer]"
                next
            }
            if (section == "interface" && trimmed ~ /^[Tt]able[[:space:]]*=/) {
                if (enable_transit == "true" && !wrote_table) {
                    print "Table = off"
                    wrote_table = 1
                }
                next
            }
            if (section == "peer" && trimmed ~ /^[Aa]llowed[Ii][Pp]s[[:space:]]*=/) {
                if (!wrote_allowed) {
                    print "AllowedIPs = " allowed_val
                    wrote_allowed = 1
                }
                next
            }
            if (trimmed == "" && section == "interface") {
                flush_table()
            }
            print line
        }
        END {
            flush_table()
            flush_allowed()
        }
    ' "$bak_conf" > "$new_conf"
    chmod 0600 "$new_conf"

    local changed=false
    if ! cmp -s "$bak_conf" "$new_conf"; then
        changed=true
        wg-quick down "$iface" >/dev/null 2>&1 || true
        install -o root -g root -m 0600 "$new_conf" "$conf_path"
        local up_output=""
        if ! up_output="$(wg-quick up "$iface" 2>&1)"; then
            install -o root -g root -m 0600 "$bak_conf" "$conf_path"
            wg-quick up "$iface" >/dev/null 2>&1 || true
            json_fail "$json_mode" "wg-quick up ${iface} failed after transit change (rolled back): ${up_output}"
        fi
    fi

    if [ "$json_mode" -eq 1 ]; then
        printf '{"ok":true,"iface":"%s","transit":%s,"changed":%s}\n' \
            "$(json_escape "$iface")" \
            "$enabled" \
            "$changed"
    else
        echo "iface=${iface}"
        echo "transit=${enabled}"
        echo "changed=${changed}"
    fi
}

get_conf_value_normalized() {
    local conf="$1"
    local key="$2"
    awk -v k="$key" '
        {
            line = $0
            sub(/\r$/, "", line)
            if (tolower(line) ~ "^[[:space:]]*" tolower(k) "[[:space:]]*=") {
                sub(/^[^=]*=/, "", line)
                gsub(/[[:space:]]+/, "", line)
                print line
                exit
            }
        }
    ' "$conf"
}

cmd_wg_ingress_sync() {
    local iface="" ipv4="" ipv6="" listen_port="" peers_b64="" use_stdin=0 json_mode=0

    while [ "$#" -gt 0 ]; do
        case "$1" in
            --iface)
                [ "$#" -ge 2 ] || json_fail "$json_mode" "--iface requires a value"
                iface="$2"; shift 2 ;;
            --ipv4)
                [ "$#" -ge 2 ] || json_fail "$json_mode" "--ipv4 requires a value"
                ipv4="$2"; shift 2 ;;
            --ipv6)
                [ "$#" -ge 2 ] || json_fail "$json_mode" "--ipv6 requires a value"
                ipv6="$2"; shift 2 ;;
            --listen-port)
                [ "$#" -ge 2 ] || json_fail "$json_mode" "--listen-port requires a value"
                listen_port="$2"; shift 2 ;;
            --peers-b64)
                [ "$#" -ge 2 ] || json_fail "$json_mode" "--peers-b64 requires a value"
                peers_b64="$2"; shift 2 ;;
            --peers-stdin)
                use_stdin=1; shift ;;
            --json)
                json_mode=1; shift ;;
            *)
                json_fail "$json_mode" "unknown option: $1" ;;
        esac
    done

    command -v wg >/dev/null 2>&1 && command -v wg-quick >/dev/null 2>&1 \
        || json_fail "$json_mode" "wireguard-tools (wg/wg-quick) is not installed"
    validate_iface "$iface" || json_fail "$json_mode" "invalid interface name: '$iface'"
    validate_cidr_v4 "$ipv4" || json_fail "$json_mode" "invalid --ipv4 CIDR: '$ipv4'"
    validate_cidr_v6 "$ipv6" || json_fail "$json_mode" "invalid --ipv6 CIDR: '$ipv6'"
    is_uint "$listen_port" && [ "$listen_port" -le 65535 ] \
        || json_fail "$json_mode" "invalid --listen-port: '$listen_port'"

    local peers_raw=""
    if [ -n "$peers_b64" ]; then
        peers_raw="$(printf '%s' "$peers_b64" | base64 -d 2>/dev/null | tr -d '\r')" \
            || json_fail "$json_mode" "invalid base64 in --peers-b64"
    elif [ "$use_stdin" -eq 1 ]; then
        peers_raw="$(cat | tr -d '\r')"
    fi

    ENSURED_CREATED=false
    ENSURED_PUBKEY=""
    ensure_wg_key_files

    local priv_key
    priv_key="$(tr -d '\r\n' < "$WG_PRIV_KEY")"
    [ -n "$priv_key" ] || json_fail "$json_mode" "server private key is empty"

    local tmp_dir
    tmp_dir="$(mktemp -d)"
    # shellcheck disable=SC2064
    trap "rm -rf '$tmp_dir'" RETURN

    local new_conf="${tmp_dir}/${iface}.conf"
    {
        echo "[Interface]"
        echo "PrivateKey = ${priv_key}"
        echo "Address = ${ipv4}, ${ipv6}"
        if [ "$listen_port" -gt 0 ]; then
            echo "ListenPort = ${listen_port}"
        fi
    } > "$new_conf"

    local peer_count=0
    local line=""
    while IFS= read -r line || [ -n "$line" ]; do
        line="${line#"${line%%[![:space:]]*}"}"
        line="${line%"${line##*[![:space:]]}"}"
        [ -z "$line" ] && continue
        [[ "$line" == \#* ]] && continue

        local -a parts=()
        read -r -a parts <<< "$line"
        [ "${#parts[@]}" -ge 3 ] || json_fail "$json_mode" "invalid peer line (expected: <pubkey> <ipv4/32> <ipv6/128>): ${line}"

        local p_pub="${parts[0]}"
        local p_v4="${parts[1]}"
        local p_v6="${parts[2]}"
        validate_pubkey "$p_pub" || json_fail "$json_mode" "invalid peer public key: '${p_pub}'"
        validate_cidr_v4 "$p_v4" || json_fail "$json_mode" "invalid peer IPv4 CIDR: '${p_v4}'"
        validate_cidr_v6 "$p_v6" || json_fail "$json_mode" "invalid peer IPv6 CIDR: '${p_v6}'"

        local p_ep="" p_ka="" p_extra="" p_psk=""
        local i
        for ((i = 3; i < ${#parts[@]}; i++)); do
            local tok="${parts[i]}"
            case "$tok" in
                endpoint=*)
                    p_ep="${tok#endpoint=}"
                    validate_endpoint "$p_ep" || json_fail "$json_mode" "invalid peer endpoint: '${p_ep}'"
                    ;;
                keepalive=*)
                    p_ka="${tok#keepalive=}"
                    is_uint "$p_ka" || json_fail "$json_mode" "invalid peer keepalive: '${p_ka}'"
                    ;;
                extra_allowed=*)
                    p_extra="${tok#extra_allowed=}"
                    local -a extra_arr=()
                    IFS=',' read -r -a extra_arr <<< "$p_extra"
                    local ec
                    for ec in "${extra_arr[@]}"; do
                        [ -z "$ec" ] && continue
                        validate_cidr "$ec" || json_fail "$json_mode" "invalid extra_allowed CIDR: '${ec}'"
                    done
                    ;;
                psk=*)
                    p_psk="${tok#psk=}"
                    validate_pubkey "$p_psk" || json_fail "$json_mode" "invalid peer preshared key"
                    ;;
                *)
                    json_fail "$json_mode" "unknown peer option: '${tok}'"
                    ;;
            esac
        done

        local p_allowed="${p_v4}, ${p_v6}"
        if [ -n "$p_extra" ]; then
            p_allowed="${p_allowed}, ${p_extra//,/, }"
        fi

        {
            echo ""
            echo "[Peer]"
            echo "PublicKey = ${p_pub}"
            if [ -n "$p_psk" ]; then
                echo "PresharedKey = ${p_psk}"
            fi
            echo "AllowedIPs = ${p_allowed}"
            if [ -n "$p_ep" ]; then
                echo "Endpoint = ${p_ep}"
            fi
            if [ -n "$p_ka" ] && [ "$p_ka" -gt 0 ]; then
                echo "PersistentKeepalive = ${p_ka}"
            fi
        } >> "$new_conf"
        peer_count=$((peer_count + 1))
    done <<< "$peers_raw"
    chmod 0600 "$new_conf"

    local conf_path="${WG_DIR}/${iface}.conf"
    local desired_addr="${ipv4}, ${ipv6}"
    desired_addr="${desired_addr//[[:space:]]/}"
    local desired_port=""
    [ "$listen_port" -gt 0 ] && desired_port="$listen_port"

    local iface_up=0
    if command -v ip >/dev/null 2>&1 && ip link show dev "$iface" >/dev/null 2>&1; then
        iface_up=1
    fi

    local can_live_reload=0
    if [ "$iface_up" -eq 1 ] && [ -f "$conf_path" ]; then
        local cur_addr cur_port
        cur_addr="$(get_conf_value_normalized "$conf_path" "Address")"
        cur_port="$(get_conf_value_normalized "$conf_path" "ListenPort")"
        if [ "$cur_addr" == "$desired_addr" ] && [ "$cur_port" == "$desired_port" ]; then
            can_live_reload=1
        fi
    fi

    local reloaded_live=false
    if [ "$can_live_reload" -eq 1 ]; then
        local bak_conf="${tmp_dir}/bak.conf"
        cp -p "$conf_path" "$bak_conf"
        install -o root -g root -m 0600 "$new_conf" "$conf_path"

        local strip_file="${WG_DIR}/${iface}-stripped.conf"
        local sync_err=""
        # Keep stripped config inside /etc/wireguard/ so Ubuntu's AppArmor profile for `wg` can read it.
        if (umask 077 && wg-quick strip "$iface" > "$strip_file" 2>"${tmp_dir}/strip.err") && wg syncconf "$iface" "$strip_file" 2>"${tmp_dir}/sync.err"; then
            rm -f "$strip_file"
            reloaded_live=true
        else
            rm -f "$strip_file"
            sync_err="$(cat "${tmp_dir}/strip.err" "${tmp_dir}/sync.err" 2>/dev/null | tr '\r\n' ' ' || true)"
            install -o root -g root -m 0600 "$bak_conf" "$conf_path"
            json_fail "$json_mode" "wg syncconf ${iface} failed: ${sync_err}"
        fi
    else
        if [ -f "$conf_path" ]; then
            wg-quick down "$iface" >/dev/null 2>&1 || true
        fi
        install -o root -g root -m 0600 "$new_conf" "$conf_path"
        local up_output=""
        if ! up_output="$(wg-quick up "$iface" 2>&1)"; then
            json_fail "$json_mode" "wg-quick up ${iface} failed: ${up_output}"
        fi
        systemctl enable "wg-quick@${iface}" >/dev/null 2>&1 || true
    fi

    local actual_port=0
    actual_port="$(wg show "$iface" listen-port 2>/dev/null || echo "${listen_port:-0}")"
    is_uint "$actual_port" || actual_port=0

    if [ "$json_mode" -eq 1 ]; then
        printf '{"ok":true,"iface":"%s","listen_port":%s,"public_key":"%s","peer_count":%s,"reloaded_live":%s}\n' \
            "$(json_escape "$iface")" \
            "$actual_port" \
            "$(json_escape "$ENSURED_PUBKEY")" \
            "$peer_count" \
            "$reloaded_live"
    else
        echo "iface=${iface}"
        echo "listen_port=${actual_port}"
        echo "public_key=${ENSURED_PUBKEY}"
        echo "peer_count=${peer_count}"
        echo "reloaded_live=${reloaded_live}"
    fi
}

cmd_wg_delete() {
    local iface="" json_mode=0
    while [ "$#" -gt 0 ]; do
        case "$1" in
            --iface)
                [ "$#" -ge 2 ] || json_fail "$json_mode" "--iface requires a value"
                iface="$2"; shift 2 ;;
            --json)
                json_mode=1; shift ;;
            *)
                json_fail "$json_mode" "unknown option: $1" ;;
        esac
    done

    validate_iface "$iface" || json_fail "$json_mode" "invalid interface name: '$iface'"

    local conf_path="${WG_DIR}/${iface}.conf"
    if command -v wg-quick >/dev/null 2>&1 && [ -f "$conf_path" ]; then
        wg-quick down "$iface" >/dev/null 2>&1 || true
    fi
    if command -v ip >/dev/null 2>&1; then
        ip link delete dev "$iface" >/dev/null 2>&1 || true
    fi
    systemctl disable "wg-quick@${iface}" >/dev/null 2>&1 || true
    rm -f "$conf_path"

    if [ "$json_mode" -eq 1 ]; then
        printf '{"ok":true,"iface":"%s","deleted":true}\n' "$(json_escape "$iface")"
    else
        echo "deleted=${iface}"
    fi
}

cmd_wg_status() {
    local json_mode=0
    while [ "$#" -gt 0 ]; do
        case "$1" in
            --json)
                json_mode=1; shift ;;
            *)
                json_fail "$json_mode" "unknown option: $1" ;;
        esac
    done

    if ! command -v wg >/dev/null 2>&1; then
        if [ "$json_mode" -eq 1 ]; then
            printf '{"ok":true,"wg_installed":false,"interfaces":[]}\n'
        else
            echo "wg_installed=false"
        fi
        return 0
    fi

    local dump=""
    dump="$(wg show all dump 2>/dev/null || true)"

    if [ "$json_mode" -eq 0 ]; then
        wg show 2>/dev/null || true
        return 0
    fi

    # wg show all dump format (tab-separated):
    # Interface line (5 fields): iface, private_key, public_key, listen_port, fwmark
    # Peer line (9 fields):      iface, peer_pub, preshared, endpoint, allowed_ips, handshake_unix, rx_bytes, tx_bytes, keepalive
    local out='{"ok":true,"wg_installed":true,"interfaces":['
    local current_iface=""
    local first_iface=1
    local first_peer=1

    while IFS=$'\t' read -r -a fields; do
        [ "${#fields[@]}" -ge 5 ] || continue
        local ifname="${fields[0]}"

        if [ "${#fields[@]}" -eq 5 ]; then
            if [ -n "$current_iface" ]; then
                out+=']}'
            fi
            if [ "$first_iface" -eq 0 ]; then
                out+=','
            fi
            first_iface=0
            first_peer=1
            current_iface="$ifname"

            local iface_pub="${fields[2]}"
            local lport="${fields[3]}"
            is_uint "$lport" || lport=0
            out+="{\"iface\":\"$(json_escape "$ifname")\",\"public_key\":\"$(json_escape "$iface_pub")\",\"listen_port\":${lport},\"peers\":["
        elif [ "${#fields[@]}" -ge 9 ]; then
            if [ "$first_peer" -eq 0 ]; then
                out+=','
            fi
            first_peer=0

            local p_pub="${fields[1]}"
            local p_ep="${fields[3]}"
            local p_allowed="${fields[4]}"
            local p_hs="${fields[5]}"
            local p_rx="${fields[6]}"
            local p_tx="${fields[7]}"
            local p_ka="${fields[8]}"

            is_uint "$p_hs" || p_hs=0
            is_uint "$p_rx" || p_rx=0
            is_uint "$p_tx" || p_tx=0
            if ! is_uint "$p_ka"; then
                p_ka=0
            fi

            local ep_json="null"
            if [ -n "$p_ep" ] && [ "$p_ep" != "(none)" ]; then
                ep_json="\"$(json_escape "$p_ep")\""
            fi

            out+="{\"public_key\":\"$(json_escape "$p_pub")\",\"endpoint\":${ep_json},\"allowed_ips\":\"$(json_escape "$p_allowed")\",\"latest_handshake_unix\":${p_hs},\"rx_bytes\":${p_rx},\"tx_bytes\":${p_tx},\"keepalive\":${p_ka}}"
        fi
    done <<< "$dump"

    if [ -n "$current_iface" ]; then
        out+=']}'
    fi
    out+=']}'
    printf '%s\n' "$out"
}

cmd_wg() {
    local subcmd="${1:-}"
    shift || true
    case "$subcmd" in
        key-ensure)
            cmd_wg_key_ensure "$@"
            ;;
        create)
            cmd_wg_create "$@"
            ;;
        set-peer)
            cmd_wg_set_peer "$@"
            ;;
        set-transit)
            cmd_wg_set_transit "$@"
            ;;
        ingress-sync)
            cmd_wg_ingress_sync "$@"
            ;;
        delete)
            cmd_wg_delete "$@"
            ;;
        status)
            cmd_wg_status "$@"
            ;;
        *)
            echo "Error: unknown wg subcommand '${subcmd}'" >&2
            usage >&2
            exit 1
            ;;
    esac
}

route_clear_kernel_state() {
    if command -v ip >/dev/null 2>&1; then
        local fam prio tables_to_flush=""
        for fam in -4 -6; do
            local rules_out=""
            rules_out="$(ip "$fam" rule show 2>/dev/null || true)"
            local prios=""
            prios="$(printf '%s\n' "$rules_out" | awk -F: '{
                p=$1; gsub(/[^0-9]/,"",p);
                if (p+0 == 10050 || (p+0 >= 10100 && p+0 <= 10999)) print p
            }' | sort -nu || true)"
            local tbls=""
            tbls="$(printf '%s\n' "$rules_out" | awk -v rmin="$FORWARD_PRIO_MIN" -v rmax="$FORWARD_PRIO_MAX" '{
                p=$1; gsub(/[^0-9]/,"",p);
                if (p+0 == 10050 || (p+0 >= rmin && p+0 <= rmax)) {
                    for (i=1; i<=NF; i++) if ($i=="lookup") print $(i+1)
                }
            }' | grep -E '^[0-9]+$' | sort -nu || true)"
            if [ -n "$tbls" ]; then
                tables_to_flush+=$'\n'"$tbls"
            fi
            for prio in $prios; do
                while ip "$fam" rule del pref "$prio" >/dev/null 2>&1; do :; done
            done
        done

        local tbl
        tables_to_flush+=$'\n'"${RETURN_TABLE}"
        if [ -r "$ROUTING_CONF" ]; then
            local conf_tbls=""
            conf_tbls="$(awk '$1=="FORWARD" && $4~/^[0-9]+$/ {print $4}' "$ROUTING_CONF" 2>/dev/null || true)"
            [ -n "$conf_tbls" ] && tables_to_flush+=$'\n'"$conf_tbls"
        fi
        for tbl in $(printf '%s\n' "$tables_to_flush" | grep -E '^[0-9]+$' | sort -nu); do
            ip -4 route flush table "$tbl" >/dev/null 2>&1 || true
            ip -6 route flush table "$tbl" >/dev/null 2>&1 || true
        done
    fi

    if command -v nft >/dev/null 2>&1; then
        nft delete table inet "$NFT_TABLE" >/dev/null 2>&1 || true
    fi
}

install_routing_service() {
    cat > "$ROUTING_SERVICE" <<'EOF'
[Unit]
Description=awg-tunnels declarative L3 routing
After=network-online.target
Wants=network-online.target

[Service]
Type=oneshot
ExecStart=/usr/local/sbin/awg-master route apply
RemainAfterExit=yes

[Install]
WantedBy=multi-user.target
EOF
    chown root:root "$ROUTING_SERVICE"
    chmod 0644 "$ROUTING_SERVICE"
    systemctl daemon-reload >/dev/null 2>&1 || true
    systemctl enable awg-routing.service >/dev/null 2>&1 || true
}

apply_routing_manifest() {
    local manifest="$1"
    local strict_ifaces="$2"
    local persist="$3"
    local json_mode="$4"

    local -a ret_cidrs=() ret_ifaces=()
    local -a fwd_cidrs=() fwd_ifaces=() fwd_tables=() fwd_prios=()
    local -a exit_cidrs=() exit_wans=()
    local -a warnings=()
    local mss_mode="on"

    local line=""
    while IFS= read -r line || [ -n "$line" ]; do
        line="${line//$'\r'/}"
        line="${line#"${line%%[![:space:]]*}"}"
        line="${line%"${line##*[![:space:]]}"}"
        [ -z "$line" ] && continue
        [[ "$line" == \#* ]] && continue

        local -a parts=()
        read -r -a parts <<< "$line"
        local kind="${parts[0]}"
        case "$kind" in
            RETURN)
                [ "${#parts[@]}" -eq 3 ] || json_fail "$json_mode" "invalid RETURN directive: ${line}"
                validate_cidr "${parts[1]}" || json_fail "$json_mode" "invalid RETURN CIDR: '${parts[1]}'"
                validate_iface "${parts[2]}" || json_fail "$json_mode" "invalid RETURN iface: '${parts[2]}'"
                ret_cidrs+=("${parts[1]}")
                ret_ifaces+=("${parts[2]}")
                ;;
            FORWARD)
                [ "${#parts[@]}" -eq 5 ] || json_fail "$json_mode" "invalid FORWARD directive: ${line}"
                validate_cidr "${parts[1]}" || json_fail "$json_mode" "invalid FORWARD CIDR: '${parts[1]}'"
                validate_iface "${parts[2]}" || json_fail "$json_mode" "invalid FORWARD iface: '${parts[2]}'"
                is_uint "${parts[3]}" && [ "${parts[3]}" -ge "$FORWARD_TABLE_MIN" ] && [ "${parts[3]}" -le "$FORWARD_TABLE_MAX" ] \
                    || json_fail "$json_mode" "invalid FORWARD table_id (expected ${FORWARD_TABLE_MIN}-${FORWARD_TABLE_MAX}): '${parts[3]}'"
                is_uint "${parts[4]}" && [ "${parts[4]}" -ge "$FORWARD_PRIO_MIN" ] && [ "${parts[4]}" -le "$FORWARD_PRIO_MAX" ] \
                    || json_fail "$json_mode" "invalid FORWARD prio (expected ${FORWARD_PRIO_MIN}-${FORWARD_PRIO_MAX}): '${parts[4]}'"
                fwd_cidrs+=("${parts[1]}")
                fwd_ifaces+=("${parts[2]}")
                fwd_tables+=("${parts[3]}")
                fwd_prios+=("${parts[4]}")
                ;;
            EXIT)
                [ "${#parts[@]}" -eq 3 ] || json_fail "$json_mode" "invalid EXIT directive: ${line}"
                validate_cidr "${parts[1]}" || json_fail "$json_mode" "invalid EXIT CIDR: '${parts[1]}'"
                if [ "${parts[2]}" != "auto" ]; then
                    validate_iface "${parts[2]}" || json_fail "$json_mode" "invalid EXIT wan iface: '${parts[2]}'"
                fi
                exit_cidrs+=("${parts[1]}")
                exit_wans+=("${parts[2]}")
                ;;
            MSS)
                [ "${#parts[@]}" -eq 2 ] || json_fail "$json_mode" "invalid MSS directive: ${line}"
                [[ "${parts[1]}" == "on" || "${parts[1]}" == "off" ]] \
                    || json_fail "$json_mode" "invalid MSS value (expected on|off): '${parts[1]}'"
                mss_mode="${parts[1]}"
                ;;
            *)
                json_fail "$json_mode" "unknown routing directive: '${kind}'"
                ;;
        esac
    done <<< "$manifest"

    local total_rules=$(( ${#ret_cidrs[@]} + ${#fwd_cidrs[@]} + ${#exit_cidrs[@]} ))
    if [ "$total_rules" -eq 0 ]; then
        route_clear_kernel_state
        rm -f "$ROUTING_CONF"
        if [ -f "$ROUTING_SERVICE" ]; then
            systemctl disable awg-routing.service >/dev/null 2>&1 || true
        fi
        if [ "$json_mode" -eq 1 ]; then
            printf '{"ok":true,"return_count":0,"forward_count":0,"exit_count":0,"mss":false,"warnings":[]}\n'
        else
            echo "cleared=true"
        fi
        return 0
    fi

    command -v ip >/dev/null 2>&1 || json_fail "$json_mode" "iproute2 (ip) is not installed"
    if [ "${#exit_cidrs[@]}" -gt 0 ] || [ "$mss_mode" == "on" ]; then
        command -v nft >/dev/null 2>&1 || json_fail "$json_mode" "nftables (nft) is not installed"
    fi

    # Collect unique WG interfaces and unique client CIDRs
    local -a wg_ifaces=()
    local -a client_v4_cidrs=()
    local -a client_v6_cidrs=()
    local iface_item cidr_item

    add_unique_str() {
        local -n arr_ref="$1"
        local val="$2"
        local existing
        for existing in "${arr_ref[@]+"${arr_ref[@]}"}"; do
            [ "$existing" == "$val" ] && return 0
        done
        arr_ref+=("$val")
    }

    for iface_item in "${ret_ifaces[@]+"${ret_ifaces[@]}"}" "${fwd_ifaces[@]+"${fwd_ifaces[@]}"}"; do
        add_unique_str wg_ifaces "$iface_item"
    done
    for cidr_item in "${ret_cidrs[@]+"${ret_cidrs[@]}"}" "${fwd_cidrs[@]+"${fwd_cidrs[@]}"}" "${exit_cidrs[@]+"${exit_cidrs[@]}"}"; do
        if is_ipv6_cidr "$cidr_item"; then
            add_unique_str client_v6_cidrs "$cidr_item"
        else
            add_unique_str client_v4_cidrs "$cidr_item"
        fi
    done

    # Check interface existence
    local idx
    if [ "$strict_ifaces" -eq 1 ]; then
        for iface_item in "${wg_ifaces[@]+"${wg_ifaces[@]}"}"; do
            ip link show dev "$iface_item" >/dev/null 2>&1 \
                || json_fail "$json_mode" "interface '${iface_item}' does not exist or is down"
        done
    fi

    # Write sysctl config & apply immediately
    {
        echo "net.ipv4.ip_forward = 1"
        echo "net.ipv6.conf.all.forwarding = 1"
        for iface_item in "${wg_ifaces[@]+"${wg_ifaces[@]}"}"; do
            echo "net.ipv4.conf.${iface_item}.rp_filter = 2"
        done
    } > "$SYSCTL_CONF"
    chmod 0644 "$SYSCTL_CONF"
    sysctl -w net.ipv4.ip_forward=1 >/dev/null 2>&1 || true
    sysctl -w net.ipv6.conf.all.forwarding=1 >/dev/null 2>&1 || true
    for iface_item in "${wg_ifaces[@]+"${wg_ifaces[@]}"}"; do
        sysctl -w "net.ipv4.conf.${iface_item}.rp_filter=2" >/dev/null 2>&1 || true
    done

    # Clear previous rules/tables owned by awg-tunnels
    route_clear_kernel_state

    # Apply RETURN rules into table 190
    local has_ret_v4=0 has_ret_v6=0
    local applied_ret=0
    for ((idx = 0; idx < ${#ret_cidrs[@]}; idx++)); do
        local rc="${ret_cidrs[idx]}"
        local ri="${ret_ifaces[idx]}"
        if ! ip link show dev "$ri" >/dev/null 2>&1; then
            warnings+=("RETURN skipped: interface '${ri}' not present for ${rc}")
            continue
        fi
        if is_ipv6_cidr "$rc"; then
            ip -6 route replace "$rc" dev "$ri" table "$RETURN_TABLE" || json_fail "$json_mode" "failed to add IPv6 RETURN route ${rc} dev ${ri}"
            has_ret_v6=1
        else
            ip -4 route replace "$rc" dev "$ri" table "$RETURN_TABLE" || json_fail "$json_mode" "failed to add IPv4 RETURN route ${rc} dev ${ri}"
            has_ret_v4=1
        fi
        applied_ret=$((applied_ret + 1))
    done
    [ "$has_ret_v4" -eq 1 ] && ip -4 rule add pref "$RETURN_PRIO" lookup "$RETURN_TABLE"
    [ "$has_ret_v6" -eq 1 ] && ip -6 rule add pref "$RETURN_PRIO" lookup "$RETURN_TABLE"

    # Apply FORWARD rules
    local applied_fwd=0
    for ((idx = 0; idx < ${#fwd_cidrs[@]}; idx++)); do
        local fc="${fwd_cidrs[idx]}"
        local fi="${fwd_ifaces[idx]}"
        local ft="${fwd_tables[idx]}"
        local fp="${fwd_prios[idx]}"
        if ! ip link show dev "$fi" >/dev/null 2>&1; then
            warnings+=("FORWARD skipped: interface '${fi}' not present for ${fc}")
            continue
        fi
        if is_ipv6_cidr "$fc"; then
            ip -6 route replace default dev "$fi" table "$ft" || json_fail "$json_mode" "failed to add IPv6 FORWARD route default dev ${fi} table ${ft}"
            ip -6 rule add pref "$fp" from "$fc" lookup "$ft" || json_fail "$json_mode" "failed to add IPv6 rule pref ${fp} from ${fc}"
        else
            ip -4 route replace default dev "$fi" table "$ft" || json_fail "$json_mode" "failed to add IPv4 FORWARD route default dev ${fi} table ${ft}"
            ip -4 rule add pref "$fp" from "$fc" lookup "$ft" || json_fail "$json_mode" "failed to add IPv4 rule pref ${fp} from ${fc}"
        fi
        applied_fwd=$((applied_fwd + 1))
    done

    # Prepare nftables rules atomically
    local wan_v4="" wan_v6=""
    wan_v4="$(detect_default_wan_v4 | tr -d '\r\n')"
    wan_v6="$(detect_default_wan_v6 | tr -d '\r\n')"

    local -a nft_nat_lines=()
    local applied_exit=0
    for ((idx = 0; idx < ${#exit_cidrs[@]}; idx++)); do
        local ec="${exit_cidrs[idx]}"
        local ew="${exit_wans[idx]}"
        if is_ipv6_cidr "$ec"; then
            local target_w6="$ew"
            [ "$target_w6" == "auto" ] && target_w6="$wan_v6"
            if [ -z "$target_w6" ]; then
                warnings+=("IPv6 default route not found for EXIT ${ec} (NAT66 skipped)")
                continue
            fi
            nft_nat_lines+=("        ip6 saddr ${ec} oifname \"${target_w6}\" masquerade")
            applied_exit=$((applied_exit + 1))
        else
            local target_w4="$ew"
            [ "$target_w4" == "auto" ] && target_w4="$wan_v4"
            if [ -z "$target_w4" ]; then
                warnings+=("IPv4 default route not found for EXIT ${ec} (masquerade skipped)")
                continue
            fi
            nft_nat_lines+=("        ip saddr ${ec} oifname \"${target_w4}\" masquerade")
            applied_exit=$((applied_exit + 1))
        fi
    done

    if command -v nft >/dev/null 2>&1; then
        local nft_script=""
        nft_script+="table inet ${NFT_TABLE}"$'\n'
        nft_script+="delete table inet ${NFT_TABLE}"$'\n'
        nft_script+="table inet ${NFT_TABLE} {"$'\n'
        nft_script+="    chain forward {"$'\n'
        nft_script+="        type filter hook forward priority -10; policy accept;"$'\n'
        if [ "$mss_mode" == "on" ]; then
            for iface_item in "${wg_ifaces[@]+"${wg_ifaces[@]}"}"; do
                nft_script+="        iifname \"${iface_item}\" tcp flags syn / syn,rst tcp option maxseg size set rt mtu"$'\n'
                nft_script+="        oifname \"${iface_item}\" tcp flags syn / syn,rst tcp option maxseg size set rt mtu"$'\n'
            done
        fi
        # Cross-subnet isolation between distinct client subnets
        local a b
        if [ "${#client_v4_cidrs[@]}" -ge 2 ]; then
            for ((a = 0; a < ${#client_v4_cidrs[@]}; a++)); do
                for ((b = 0; b < ${#client_v4_cidrs[@]}; b++)); do
                    [ "$a" -eq "$b" ] && continue
                    nft_script+="        ip saddr ${client_v4_cidrs[a]} ip daddr ${client_v4_cidrs[b]} drop"$'\n'
                done
            done
        fi
        if [ "${#client_v6_cidrs[@]}" -ge 2 ]; then
            for ((a = 0; a < ${#client_v6_cidrs[@]}; a++)); do
                for ((b = 0; b < ${#client_v6_cidrs[@]}; b++)); do
                    [ "$a" -eq "$b" ] && continue
                    nft_script+="        ip6 saddr ${client_v6_cidrs[a]} ip6 daddr ${client_v6_cidrs[b]} drop"$'\n'
                done
            done
        fi
        nft_script+="    }"$'\n'
        if [ "${#nft_nat_lines[@]}" -gt 0 ]; then
            nft_script+="    chain postrouting {"$'\n'
            nft_script+="        type nat hook postrouting priority srcnat; policy accept;"$'\n'
            local nl
            for nl in "${nft_nat_lines[@]}"; do
                nft_script+="${nl}"$'\n'
            done
            nft_script+="    }"$'\n'
        fi
        nft_script+="}"$'\n'

        local nft_err=""
        if ! nft_err="$(printf '%s' "$nft_script" | nft -f - 2>&1)"; then
            json_fail "$json_mode" "failed to apply nftables rules: ${nft_err}"
        fi
    fi

    if is_ufw_forward_drop; then
        warnings+=("UFW is active with DEFAULT_FORWARD_POLICY!=ACCEPT; forwarded client traffic may be blocked")
    fi

    if [ "$persist" -eq 1 ]; then
        install -d -o root -g root -m 0700 "$STATE_DIR"
        printf '%s\n' "$manifest" > "$ROUTING_CONF"
        chown root:root "$ROUTING_CONF"
        chmod 0600 "$ROUTING_CONF"
        install_routing_service
    fi

    local mss_json=false
    [ "$mss_mode" == "on" ] && mss_json=true
    local warnings_json
    warnings_json="$(json_string_array "${warnings[@]+"${warnings[@]}"}")"

    if [ "$json_mode" -eq 1 ]; then
        printf '{"ok":true,"return_count":%s,"forward_count":%s,"exit_count":%s,"mss":%s,"warnings":%s}\n' \
            "$applied_ret" \
            "$applied_fwd" \
            "$applied_exit" \
            "$mss_json" \
            "$warnings_json"
    else
        echo "return_count=${applied_ret}"
        echo "forward_count=${applied_fwd}"
        echo "exit_count=${applied_exit}"
        echo "mss=${mss_json}"
        for w in "${warnings[@]+"${warnings[@]}"}"; do
            echo "warning=${w}"
        done
    fi
}

cmd_route_sync() {
    local manifest_b64="" has_manifest_b64=0 json_mode=0
    while [ "$#" -gt 0 ]; do
        case "$1" in
            --manifest-b64)
                [ "$#" -ge 2 ] || json_fail "$json_mode" "--manifest-b64 requires a value"
                has_manifest_b64=1
                manifest_b64="$2"; shift 2 ;;
            --json)
                json_mode=1; shift ;;
            *)
                json_fail "$json_mode" "unknown option: $1" ;;
        esac
    done

    local manifest=""
    if [ "$has_manifest_b64" -eq 1 ]; then
        if [ -n "$manifest_b64" ]; then
            manifest="$(printf '%s' "$manifest_b64" | base64 -d 2>/dev/null | tr -d '\r')" \
                || json_fail "$json_mode" "invalid base64 in --manifest-b64"
        fi
    else
        manifest="$(cat | tr -d '\r')"
    fi

    apply_routing_manifest "$manifest" 1 1 "$json_mode"
}

cmd_route_apply() {
    local json_mode=0
    while [ "$#" -gt 0 ]; do
        case "$1" in
            --json)
                json_mode=1; shift ;;
            *)
                json_fail "$json_mode" "unknown option: $1" ;;
        esac
    done

    if [ ! -s "$ROUTING_CONF" ]; then
        if [ "$json_mode" -eq 1 ]; then
            printf '{"ok":true,"return_count":0,"forward_count":0,"exit_count":0,"mss":false,"warnings":["no persisted routing.conf found"]}\n'
        else
            echo "no persisted routing.conf found"
        fi
        return 0
    fi

    local manifest=""
    manifest="$(cat "$ROUTING_CONF" | tr -d '\r')"
    apply_routing_manifest "$manifest" 0 0 "$json_mode"
}

cmd_route_clear() {
    local json_mode=0
    while [ "$#" -gt 0 ]; do
        case "$1" in
            --json)
                json_mode=1; shift ;;
            *)
                json_fail "$json_mode" "unknown option: $1" ;;
        esac
    done

    route_clear_kernel_state
    rm -f "$ROUTING_CONF"
    if [ -f "$ROUTING_SERVICE" ]; then
        systemctl disable awg-routing.service >/dev/null 2>&1 || true
    fi

    if [ "$json_mode" -eq 1 ]; then
        printf '{"ok":true,"cleared":true}\n'
    else
        echo "cleared=true"
    fi
}

cmd_route_status() {
    local json_mode=0
    while [ "$#" -gt 0 ]; do
        case "$1" in
            --json)
                json_mode=1; shift ;;
            *)
                json_fail "$json_mode" "unknown option: $1" ;;
        esac
    done

    local has_config=false
    [ -s "$ROUTING_CONF" ] && has_config=true

    local fwd_v4=false fwd_v6=false
    [ "$(sysctl -n net.ipv4.ip_forward 2>/dev/null || echo 0)" == "1" ] && fwd_v4=true
    [ "$(sysctl -n net.ipv6.conf.all.forwarding 2>/dev/null || echo 0)" == "1" ] && fwd_v6=true

    local nft_present=false
    if command -v nft >/dev/null 2>&1 && nft list table inet "$NFT_TABLE" >/dev/null 2>&1; then
        nft_present=true
    fi

    local svc_enabled=false
    if command -v systemctl >/dev/null 2>&1 && systemctl is-enabled awg-routing.service >/dev/null 2>&1; then
        svc_enabled=true
    fi

    local rule_count_v4=0 rule_count_v6=0
    if command -v ip >/dev/null 2>&1; then
        rule_count_v4="$(ip -4 rule show 2>/dev/null | awk -F: '{p=$1; gsub(/[^0-9]/,"",p); if(p+0==10050 || (p+0>=10100 && p+0<=10999)) c++} END{print c+0}')"
        rule_count_v6="$(ip -6 rule show 2>/dev/null | awk -F: '{p=$1; gsub(/[^0-9]/,"",p); if(p+0==10050 || (p+0>=10100 && p+0<=10999)) c++} END{print c+0}')"
    fi

    local wan_v4 wan_v6
    wan_v4="$(detect_default_wan_v4 | tr -d '\r\n')"
    wan_v6="$(detect_default_wan_v6 | tr -d '\r\n')"

    local -a warnings=()
    if is_ufw_forward_drop; then
        warnings+=("UFW is active with DEFAULT_FORWARD_POLICY!=ACCEPT; forwarded client traffic may be blocked")
    fi
    if [ "$has_config" == "true" ] && [ -z "$wan_v6" ]; then
        warnings+=("IPv6 default route not found on host")
    fi

    if [ "$json_mode" -eq 1 ]; then
        printf '{"ok":true,"has_config":%s,"ip_forward_v4":%s,"ip_forward_v6":%s,"nft_table_present":%s,"service_enabled":%s,"rule_count_v4":%s,"rule_count_v6":%s,"default_wan_v4":%s,"default_wan_v6":%s,"warnings":%s}\n' \
            "$has_config" \
            "$fwd_v4" \
            "$fwd_v6" \
            "$nft_present" \
            "$svc_enabled" \
            "$rule_count_v4" \
            "$rule_count_v6" \
            "$(json_nullable_string "$wan_v4")" \
            "$(json_nullable_string "$wan_v6")" \
            "$(json_string_array "${warnings[@]+"${warnings[@]}"}")"
    else
        echo "has_config=${has_config}"
        echo "ip_forward_v4=${fwd_v4}"
        echo "ip_forward_v6=${fwd_v6}"
        echo "nft_table_present=${nft_present}"
        echo "service_enabled=${svc_enabled}"
        echo "rule_count_v4=${rule_count_v4}"
        echo "rule_count_v6=${rule_count_v6}"
        echo "default_wan_v4=${wan_v4:-none}"
        echo "default_wan_v6=${wan_v6:-none}"
    fi
}

cmd_route() {
    local subcmd="${1:-status}"
    shift || true
    case "$subcmd" in
        sync)
            cmd_route_sync "$@"
            ;;
        apply)
            cmd_route_apply "$@"
            ;;
        status)
            cmd_route_status "$@"
            ;;
        clear)
            cmd_route_clear "$@"
            ;;
        *)
            echo "Error: unknown route subcommand '${subcmd}'" >&2
            usage >&2
            exit 1
            ;;
    esac
}

cmd_awg_key_ensure() {
    local json_mode=0
    while [ "$#" -gt 0 ]; do
        case "$1" in
            --json)
                json_mode=1
                shift
                ;;
            *)
                json_fail "$json_mode" "unknown option: $1"
                ;;
        esac
    done

    command -v awg >/dev/null 2>&1 || json_fail "$json_mode" "amneziawg-tools (awg) is not installed"

    ENSURED_CREATED=false
    ENSURED_PUBKEY=""
    ensure_awg_key_files

    if [ "$json_mode" -eq 1 ]; then
        printf '{"ok":true,"created":%s,"public_key":"%s"}\n' \
            "$ENSURED_CREATED" \
            "$(json_escape "$ENSURED_PUBKEY")"
    else
        echo "created=${ENSURED_CREATED}"
        echo "public_key=${ENSURED_PUBKEY}"
    fi
}

parse_awg_h_range() {
    local val="$1"
    local min_allowed="$2"
    if [[ "$val" =~ ^([0-9]+)-([0-9]+)$ ]]; then
        PARSED_H_MIN="${BASH_REMATCH[1]}"
        PARSED_H_MAX="${BASH_REMATCH[2]}"
    elif [[ "$val" =~ ^[0-9]+$ ]]; then
        PARSED_H_MIN="$val"
        PARSED_H_MAX="$val"
    else
        return 1
    fi
    [ "$PARSED_H_MIN" -ge "$min_allowed" ] && \
    [ "$PARSED_H_MAX" -le 4294967295 ] && \
    [ "$PARSED_H_MIN" -le "$PARSED_H_MAX" ]
}

parse_awg_uint_range() {
    local val="$1"
    local min_allowed="$2"
    local max_allowed="$3"
    if [[ "$val" =~ ^([0-9]+)-([0-9]+)$ ]]; then
        PARSED_RANGE_MIN="${BASH_REMATCH[1]}"
        PARSED_RANGE_MAX="${BASH_REMATCH[2]}"
    elif [[ "$val" =~ ^[0-9]+$ ]]; then
        PARSED_RANGE_MIN="$val"
        PARSED_RANGE_MAX="$val"
    else
        return 1
    fi
    [ "$PARSED_RANGE_MIN" -ge "$min_allowed" ] && \
    [ "$PARSED_RANGE_MAX" -le "$max_allowed" ] && \
    [ "$PARSED_RANGE_MIN" -le "$PARSED_RANGE_MAX" ]
}

normalize_awg_bool() {
    local raw="${1,,}"
    case "$raw" in
        true|on|1)
            printf 'on'
            return 0
            ;;
        false|off|0)
            printf 'off'
            return 0
            ;;
        *)
            return 1
            ;;
    esac
}

cmd_awg_ingress_sync() {
    local iface="" ipv4="" ipv6="" listen_port=""
    local jc="" jmin="" jmax="" s1="" s2="" s3="" s4="" h1="" h2="" h3="" h4=""
    local hpk="" random_trailers="" disable_cookies="" content_padding_addition=""
    local i1="" i2="" i3="" i4="" i5=""
    local peers_b64="" use_stdin=0 json_mode=0

    while [ "$#" -gt 0 ]; do
        case "$1" in
            --iface) [ "$#" -ge 2 ] || json_fail "$json_mode" "--iface requires a value"; iface="$2"; shift 2 ;;
            --ipv4) [ "$#" -ge 2 ] || json_fail "$json_mode" "--ipv4 requires a value"; ipv4="$2"; shift 2 ;;
            --ipv6) [ "$#" -ge 2 ] || json_fail "$json_mode" "--ipv6 requires a value"; ipv6="$2"; shift 2 ;;
            --listen-port) [ "$#" -ge 2 ] || json_fail "$json_mode" "--listen-port requires a value"; listen_port="$2"; shift 2 ;;
            --jc) [ "$#" -ge 2 ] || json_fail "$json_mode" "--jc requires a value"; jc="$2"; shift 2 ;;
            --jmin) [ "$#" -ge 2 ] || json_fail "$json_mode" "--jmin requires a value"; jmin="$2"; shift 2 ;;
            --jmax) [ "$#" -ge 2 ] || json_fail "$json_mode" "--jmax requires a value"; jmax="$2"; shift 2 ;;
            --s1) [ "$#" -ge 2 ] || json_fail "$json_mode" "--s1 requires a value"; s1="$2"; shift 2 ;;
            --s2) [ "$#" -ge 2 ] || json_fail "$json_mode" "--s2 requires a value"; s2="$2"; shift 2 ;;
            --s3) [ "$#" -ge 2 ] || json_fail "$json_mode" "--s3 requires a value"; s3="$2"; shift 2 ;;
            --s4) [ "$#" -ge 2 ] || json_fail "$json_mode" "--s4 requires a value"; s4="$2"; shift 2 ;;
            --h1) [ "$#" -ge 2 ] || json_fail "$json_mode" "--h1 requires a value"; h1="$2"; shift 2 ;;
            --h2) [ "$#" -ge 2 ] || json_fail "$json_mode" "--h2 requires a value"; h2="$2"; shift 2 ;;
            --h3) [ "$#" -ge 2 ] || json_fail "$json_mode" "--h3 requires a value"; h3="$2"; shift 2 ;;
            --h4) [ "$#" -ge 2 ] || json_fail "$json_mode" "--h4 requires a value"; h4="$2"; shift 2 ;;
            --header-protection-key) [ "$#" -ge 2 ] || json_fail "$json_mode" "--header-protection-key requires a value"; hpk="$2"; shift 2 ;;
            --random-trailers) [ "$#" -ge 2 ] || json_fail "$json_mode" "--random-trailers requires a value"; random_trailers="$2"; shift 2 ;;
            --disable-cookies) [ "$#" -ge 2 ] || json_fail "$json_mode" "--disable-cookies requires a value"; disable_cookies="$2"; shift 2 ;;
            --content-padding-addition) [ "$#" -ge 2 ] || json_fail "$json_mode" "--content-padding-addition requires a value"; content_padding_addition="$2"; shift 2 ;;
            --i1) [ "$#" -ge 2 ] || json_fail "$json_mode" "--i1 requires a value"; i1="$2"; shift 2 ;;
            --i2) [ "$#" -ge 2 ] || json_fail "$json_mode" "--i2 requires a value"; i2="$2"; shift 2 ;;
            --i3) [ "$#" -ge 2 ] || json_fail "$json_mode" "--i3 requires a value"; i3="$2"; shift 2 ;;
            --i4) [ "$#" -ge 2 ] || json_fail "$json_mode" "--i4 requires a value"; i4="$2"; shift 2 ;;
            --i5) [ "$#" -ge 2 ] || json_fail "$json_mode" "--i5 requires a value"; i5="$2"; shift 2 ;;
            --peers-b64) [ "$#" -ge 2 ] || json_fail "$json_mode" "--peers-b64 requires a value"; peers_b64="$2"; shift 2 ;;
            --peers-stdin) use_stdin=1; shift ;;
            --json) json_mode=1; shift ;;
            *) json_fail "$json_mode" "unknown option: $1" ;;
        esac
    done

    command -v awg >/dev/null 2>&1 && command -v awg-quick >/dev/null 2>&1 \
        || json_fail "$json_mode" "amneziawg-tools (awg/awg-quick) is not installed"

    validate_iface "$iface" || json_fail "$json_mode" "invalid interface name: '$iface'"
    validate_cidr_v4 "$ipv4" || json_fail "$json_mode" "invalid --ipv4 CIDR: '$ipv4'"
    validate_cidr_v6 "$ipv6" || json_fail "$json_mode" "invalid --ipv6 CIDR: '$ipv6'"
    is_uint "$listen_port" && [ "$listen_port" -le 65535 ] \
        || json_fail "$json_mode" "invalid --listen-port: '$listen_port'"

    if [ -n "$jc" ] || [ -n "$jmin" ] || [ -n "$jmax" ]; then
        is_uint "$jc" && [ "$jc" -ge 1 ] && [ "$jc" -le 128 ] \
            || json_fail "$json_mode" "invalid --jc (expected 1-128): '$jc'"
        is_uint "$jmin" && [ "$jmin" -ge 1 ] && [ "$jmin" -lt 1280 ] \
            || json_fail "$json_mode" "invalid --jmin (expected 1-1279): '$jmin'"
        is_uint "$jmax" && [ "$jmax" -gt "$jmin" ] && [ "$jmax" -le 1280 ] \
            || json_fail "$json_mode" "invalid --jmax (expected ${jmin} < Jmax <= 1280): '$jmax'"
    fi
    if [ -n "$random_trailers" ]; then
        random_trailers="$(normalize_awg_bool "$random_trailers")" \
            || json_fail "$json_mode" "invalid --random-trailers (expected on|off|true|false|1|0): '$random_trailers'"
    fi
    if [ -n "$disable_cookies" ]; then
        disable_cookies="$(normalize_awg_bool "$disable_cookies")" \
            || json_fail "$json_mode" "invalid --disable-cookies (expected on|off|true|false|1|0): '$disable_cookies'"
    fi
    if [ -n "$content_padding_addition" ]; then
        PARSED_RANGE_MIN=0
        PARSED_RANGE_MAX=0
        parse_awg_uint_range "$content_padding_addition" 0 1280 \
            || json_fail "$json_mode" "invalid --content-padding-addition (expected 0-1280 or min-max): '$content_padding_addition'"
    fi
    is_uint "$s1" && [ "$s1" -le 1132 ] \
        || json_fail "$json_mode" "invalid --s1 (expected 0-1132): '$s1'"
    is_uint "$s2" && [ "$s2" -le 1188 ] \
        || json_fail "$json_mode" "invalid --s2 (expected 0-1188): '$s2'"
    [ "$((s1 + 56))" -ne "$s2" ] \
        || json_fail "$json_mode" "invalid S1/S2: S1 + 56 must not equal S2"
    is_uint "$s3" && [ "$s3" -le 1132 ] \
        || json_fail "$json_mode" "invalid or missing --s3 (AWG 2.0+ requires 0-1132): '$s3'"
    is_uint "$s4" && [ "$s4" -le 1188 ] \
        || json_fail "$json_mode" "invalid or missing --s4 (AWG 2.0+ requires 0-1188): '$s4'"

    local h_min_allowed=5
    if [ -n "$hpk" ]; then
        validate_pubkey "$hpk" || json_fail "$json_mode" "invalid --header-protection-key (expected 32-byte base64)"
        if [ "$s1" -lt 12 ] || [ "$s2" -lt 12 ] || [ "$s3" -lt 12 ] || [ "$s4" -lt 12 ]; then
            json_fail "$json_mode" "AWG 3.1 HeaderProtectionKey requires S1, S2, S3, and S4 to be at least 12"
        fi
        h_min_allowed=1
    fi

    local -a h_mins=() h_maxs=()
    local hv
    for hv in "$h1" "$h2" "$h3" "$h4"; do
        PARSED_H_MIN=0
        PARSED_H_MAX=0
        parse_awg_h_range "$hv" "$h_min_allowed" \
            || json_fail "$json_mode" "invalid H1-H4 value or range (min=${h_min_allowed}): '$hv'"
        h_mins+=("$PARSED_H_MIN")
        h_maxs+=("$PARSED_H_MAX")
    done

    local hi hj
    for ((hi = 0; hi < 4; hi++)); do
        for ((hj = hi + 1; hj < 4; hj++)); do
            if [ "${h_mins[hi]}" -le "${h_maxs[hj]}" ] && [ "${h_mins[hj]}" -le "${h_maxs[hi]}" ]; then
                json_fail "$json_mode" "H1, H2, H3, and H4 values/ranges must not overlap"
            fi
        done
    done

    local peers_raw=""
    if [ -n "$peers_b64" ]; then
        peers_raw="$(printf '%s' "$peers_b64" | base64 -d 2>/dev/null | tr -d '\r')" \
            || json_fail "$json_mode" "invalid base64 in --peers-b64"
    elif [ "$use_stdin" -eq 1 ]; then
        peers_raw="$(cat | tr -d '\r')"
    fi

    ENSURED_CREATED=false
    ENSURED_PUBKEY=""
    ensure_awg_key_files

    local priv_key
    priv_key="$(tr -d '\r\n' < "$AWG_PRIV_KEY")"
    [ -n "$priv_key" ] || json_fail "$json_mode" "server AmneziaWG private key is empty"

    local tmp_dir
    tmp_dir="$(mktemp -d)"
    # shellcheck disable=SC2064
    trap "rm -rf '$tmp_dir'" RETURN

    local new_conf="${tmp_dir}/${iface}.conf"
    {
        echo "[Interface]"
        echo "PrivateKey = ${priv_key}"
        echo "Address = ${ipv4}, ${ipv6}"
        if [ "$listen_port" -gt 0 ]; then
            echo "ListenPort = ${listen_port}"
        fi
        if [ -n "$jc" ]; then
            echo "Jc = ${jc}"
            echo "Jmin = ${jmin}"
            echo "Jmax = ${jmax}"
        fi
        echo "S1 = ${s1}"
        echo "S2 = ${s2}"
        echo "S3 = ${s3}"
        echo "S4 = ${s4}"
        echo "H1 = ${h1}"
        echo "H2 = ${h2}"
        echo "H3 = ${h3}"
        echo "H4 = ${h4}"
        [ -n "$hpk" ] && echo "HeaderProtectionKey = ${hpk}"
        [ "$random_trailers" == "on" ] && echo "RandomTrailers = on"
        [ "$disable_cookies" == "on" ] && echo "DisableCookies = on"
        [ -n "$content_padding_addition" ] && echo "ContentPaddingAddition = ${content_padding_addition}"
        [ -n "$i1" ] && echo "I1 = ${i1}"
        [ -n "$i2" ] && echo "I2 = ${i2}"
        [ -n "$i3" ] && echo "I3 = ${i3}"
        [ -n "$i4" ] && echo "I4 = ${i4}"
        [ -n "$i5" ] && echo "I5 = ${i5}"
    } > "$new_conf"

    local peer_count=0
    local line=""
    while IFS= read -r line || [ -n "$line" ]; do
        line="${line#"${line%%[![:space:]]*}"}"
        line="${line%"${line##*[![:space:]]}"}"
        [ -z "$line" ] && continue
        [[ "$line" == \#* ]] && continue

        local -a parts=()
        read -r -a parts <<< "$line"
        [ "${#parts[@]}" -ge 3 ] || json_fail "$json_mode" "invalid peer line (expected: <pubkey> <ipv4/32> <ipv6/128>): ${line}"

        local p_pub="${parts[0]}"
        local p_v4="${parts[1]}"
        local p_v6="${parts[2]}"
        validate_pubkey "$p_pub" || json_fail "$json_mode" "invalid peer public key: '${p_pub}'"
        validate_cidr_v4 "$p_v4" || json_fail "$json_mode" "invalid peer IPv4 CIDR: '${p_v4}'"
        validate_cidr_v6 "$p_v6" || json_fail "$json_mode" "invalid peer IPv6 CIDR: '${p_v6}'"

        local p_ep="" p_ka="" p_extra="" p_psk=""
        local i
        for ((i = 3; i < ${#parts[@]}; i++)); do
            local tok="${parts[i]}"
            case "$tok" in
                endpoint=*)
                    p_ep="${tok#endpoint=}"
                    validate_endpoint "$p_ep" || json_fail "$json_mode" "invalid peer endpoint: '${p_ep}'"
                    ;;
                keepalive=*)
                    p_ka="${tok#keepalive=}"
                    is_uint "$p_ka" || json_fail "$json_mode" "invalid peer keepalive: '${p_ka}'"
                    ;;
                extra_allowed=*)
                    p_extra="${tok#extra_allowed=}"
                    local -a extra_arr=()
                    IFS=',' read -r -a extra_arr <<< "$p_extra"
                    local ec
                    for ec in "${extra_arr[@]}"; do
                        [ -z "$ec" ] && continue
                        validate_cidr "$ec" || json_fail "$json_mode" "invalid extra_allowed CIDR: '${ec}'"
                    done
                    ;;
                psk=*)
                    p_psk="${tok#psk=}"
                    validate_pubkey "$p_psk" || json_fail "$json_mode" "invalid peer preshared key"
                    ;;
                *)
                    json_fail "$json_mode" "unknown peer option: '${tok}'"
                    ;;
            esac
        done

        local p_allowed="${p_v4}, ${p_v6}"
        if [ -n "$p_extra" ]; then
            p_allowed="${p_allowed}, ${p_extra//,/, }"
        fi

        {
            echo ""
            echo "[Peer]"
            echo "PublicKey = ${p_pub}"
            if [ -n "$p_psk" ]; then
                echo "PresharedKey = ${p_psk}"
            fi
            echo "AllowedIPs = ${p_allowed}"
            if [ -n "$p_ep" ]; then
                echo "Endpoint = ${p_ep}"
            fi
            if [ -n "$p_ka" ] && [ "$p_ka" -gt 0 ]; then
                echo "PersistentKeepalive = ${p_ka}"
            fi
        } >> "$new_conf"
        peer_count=$((peer_count + 1))
    done <<< "$peers_raw"
    chmod 0600 "$new_conf"

    install -d -o root -g root -m 0700 "$AWG_DIR"
    local conf_path="${AWG_DIR}/${iface}.conf"

    local iface_up=0
    if command -v ip >/dev/null 2>&1 && ip link show dev "$iface" >/dev/null 2>&1; then
        iface_up=1
    fi

    local can_live_reload=0
    if [ "$iface_up" -eq 1 ] && [ -f "$conf_path" ]; then
        local old_if new_if
        old_if="$(get_interface_section_normalized "$conf_path")"
        new_if="$(get_interface_section_normalized "$new_conf")"
        if [ "$old_if" == "$new_if" ]; then
            can_live_reload=1
        fi
    fi

    local reloaded_live=false
    if [ "$can_live_reload" -eq 1 ]; then
        local bak_conf="${tmp_dir}/bak.conf"
        cp -p "$conf_path" "$bak_conf"
        install -o root -g root -m 0600 "$new_conf" "$conf_path"

        local strip_file="${AWG_DIR}/${iface}-stripped.conf"
        local sync_err=""
        # Keep stripped config inside /etc/amnezia/amneziawg/ so AppArmor profiles can read it.
        if (umask 077 && awg-quick strip "$iface" > "$strip_file" 2>"${tmp_dir}/strip.err") && awg syncconf "$iface" "$strip_file" 2>"${tmp_dir}/sync.err"; then
            rm -f "$strip_file"
            reloaded_live=true
        else
            rm -f "$strip_file"
            sync_err="$(cat "${tmp_dir}/strip.err" "${tmp_dir}/sync.err" 2>/dev/null | tr '\r\n' ' ' || true)"
            install -o root -g root -m 0600 "$bak_conf" "$conf_path"
            json_fail "$json_mode" "awg syncconf ${iface} failed: ${sync_err}"
        fi
    else
        if [ -f "$conf_path" ]; then
            awg-quick down "$iface" >/dev/null 2>&1 || true
        fi
        install -o root -g root -m 0600 "$new_conf" "$conf_path"
        local up_output=""
        if ! up_output="$(awg-quick up "$iface" 2>&1)"; then
            json_fail "$json_mode" "awg-quick up ${iface} failed: ${up_output}"
        fi
        systemctl enable "awg-quick@${iface}" >/dev/null 2>&1 || true
    fi

    local actual_port=0
    actual_port="$(awg show "$iface" listen-port 2>/dev/null || echo "${listen_port:-0}")"
    is_uint "$actual_port" || actual_port=0

    if [ "$json_mode" -eq 1 ]; then
        printf '{"ok":true,"iface":"%s","listen_port":%s,"public_key":"%s","peer_count":%s,"reloaded_live":%s}\n' \
            "$(json_escape "$iface")" \
            "$actual_port" \
            "$(json_escape "$ENSURED_PUBKEY")" \
            "$peer_count" \
            "$reloaded_live"
    else
        echo "iface=${iface}"
        echo "listen_port=${actual_port}"
        echo "public_key=${ENSURED_PUBKEY}"
        echo "peer_count=${peer_count}"
        echo "reloaded_live=${reloaded_live}"
    fi
}

cmd_awg_delete() {
    local iface="" json_mode=0
    while [ "$#" -gt 0 ]; do
        case "$1" in
            --iface)
                [ "$#" -ge 2 ] || json_fail "$json_mode" "--iface requires a value"
                iface="$2"; shift 2 ;;
            --json)
                json_mode=1; shift ;;
            *)
                json_fail "$json_mode" "unknown option: $1" ;;
        esac
    done

    validate_iface "$iface" || json_fail "$json_mode" "invalid interface name: '$iface'"

    local conf_path="${AWG_DIR}/${iface}.conf"
    if command -v awg-quick >/dev/null 2>&1 && [ -f "$conf_path" ]; then
        awg-quick down "$iface" >/dev/null 2>&1 || true
    fi
    if command -v ip >/dev/null 2>&1; then
        ip link delete dev "$iface" >/dev/null 2>&1 || true
    fi
    systemctl disable "awg-quick@${iface}" >/dev/null 2>&1 || true
    rm -f "$conf_path"

    if [ "$json_mode" -eq 1 ]; then
        printf '{"ok":true,"iface":"%s","deleted":true}\n' "$(json_escape "$iface")"
    else
        echo "deleted=${iface}"
    fi
}

cmd_awg_status() {
    local json_mode=0
    while [ "$#" -gt 0 ]; do
        case "$1" in
            --json)
                json_mode=1; shift ;;
            *)
                json_fail "$json_mode" "unknown option: $1" ;;
        esac
    done

    if ! command -v awg >/dev/null 2>&1; then
        if [ "$json_mode" -eq 1 ]; then
            printf '{"ok":true,"awg_installed":false,"interfaces":[]}\n'
        else
            echo "awg_installed=false"
        fi
        return 0
    fi

    local dump=""
    dump="$(awg show all dump 2>/dev/null || true)"

    if [ "$json_mode" -eq 0 ]; then
        awg show 2>/dev/null || true
        return 0
    fi

    local out='{"ok":true,"awg_installed":true,"interfaces":['
    local current_iface=""
    local first_iface=1
    local first_peer=1

    while IFS=$'\t' read -r -a fields; do
        [ "${#fields[@]}" -ge 4 ] || continue
        local ifname="${fields[0]}"

        if [ "$ifname" != "$current_iface" ]; then
            if [ -n "$current_iface" ]; then
                out+=']}'
            fi
            if [ "$first_iface" -eq 0 ]; then
                out+=','
            fi
            first_iface=0
            first_peer=1
            current_iface="$ifname"

            local iface_pub="${fields[2]}"
            local lport="${fields[3]}"
            is_uint "$lport" || lport=0
            out+="{\"iface\":\"$(json_escape "$ifname")\",\"public_key\":\"$(json_escape "$iface_pub")\",\"listen_port\":${lport},\"peers\":["
        elif [ "${#fields[@]}" -ge 9 ]; then
            if [ "$first_peer" -eq 0 ]; then
                out+=','
            fi
            first_peer=0

            local p_pub="${fields[1]}"
            local p_ep="${fields[3]}"
            local p_allowed="${fields[4]}"
            local p_hs="${fields[5]}"
            local p_rx="${fields[6]}"
            local p_tx="${fields[7]}"
            local p_ka="${fields[8]}"

            is_uint "$p_hs" || p_hs=0
            is_uint "$p_rx" || p_rx=0
            is_uint "$p_tx" || p_tx=0
            is_uint "$p_ka" || p_ka=0

            local ep_json="null"
            if [ -n "$p_ep" ] && [ "$p_ep" != "(none)" ]; then
                ep_json="\"$(json_escape "$p_ep")\""
            fi

            out+="{\"public_key\":\"$(json_escape "$p_pub")\",\"endpoint\":${ep_json},\"allowed_ips\":\"$(json_escape "$p_allowed")\",\"latest_handshake_unix\":${p_hs},\"rx_bytes\":${p_rx},\"tx_bytes\":${p_tx},\"keepalive\":${p_ka}}"
        fi
    done <<< "$dump"

    if [ -n "$current_iface" ]; then
        out+=']}'
    fi
    out+=']}'
    printf '%s\n' "$out"
}

cmd_awg() {
    local subcmd="${1:-}"
    shift || true
    case "$subcmd" in
        key-ensure)
            cmd_awg_key_ensure "$@"
            ;;
        ingress-sync)
            cmd_awg_ingress_sync "$@"
            ;;
        delete)
            cmd_awg_delete "$@"
            ;;
        status)
            cmd_awg_status "$@"
            ;;
        *)
            echo "Error: unknown awg subcommand '${subcmd}'" >&2
            usage >&2
            exit 1
            ;;
    esac
}

cmd_ping_target() {
    local target="" count="2" timeout_sec="2" json_mode=0

    while [ "$#" -gt 0 ]; do
        case "$1" in
            --target)
                [ "$#" -ge 2 ] || json_fail "$json_mode" "--target requires a value"
                target="$2"; shift 2 ;;
            --count)
                [ "$#" -ge 2 ] || json_fail "$json_mode" "--count requires a value"
                count="$2"; shift 2 ;;
            --timeout)
                [ "$#" -ge 2 ] || json_fail "$json_mode" "--timeout requires a value"
                timeout_sec="$2"; shift 2 ;;
            --json)
                json_mode=1; shift ;;
            *)
                json_fail "$json_mode" "unknown option: $1" ;;
        esac
    done

    [[ "$target" =~ ^[0-9a-fA-F.:]+$ ]] || json_fail "$json_mode" "invalid target IP: '$target'"
    is_uint "$count" && [ "$count" -ge 1 ] && [ "$count" -le 10 ] || json_fail "$json_mode" "invalid count: '$count'"
    is_uint "$timeout_sec" && [ "$timeout_sec" -ge 1 ] && [ "$timeout_sec" -le 10 ] || json_fail "$json_mode" "invalid timeout: '$timeout_sec'"

    local family_flag="-4"
    if [[ "$target" == *:* ]]; then
        family_flag="-6"
    fi

    local ping_out=""
    local rc=0
    ping_out="$(LC_ALL=C ping "$family_flag" -n -c "$count" -W "$timeout_sec" "$target" 2>&1)" || rc=$?

    local loss="100"
    local parsed_loss=""
    parsed_loss="$(printf '%s\n' "$ping_out" | sed -n 's/.* \([0-9.]*\)% packet loss.*/\1/p' | head -n 1)"
    if [ -n "$parsed_loss" ]; then
        loss="$parsed_loss"
    fi

    local avg_rtt="null"
    local parsed_avg=""
    parsed_avg="$(printf '%s\n' "$ping_out" | sed -n 's/.*= [0-9.]*\/\([0-9.]*\)\/.*/\1/p' | head -n 1)"
    if [ -n "$parsed_avg" ]; then
        avg_rtt="$parsed_avg"
    fi

    local reachable=false
    if [ "$rc" -eq 0 ] && [ "$avg_rtt" != "null" ]; then
        reachable=true
    fi

    if [ "$json_mode" -eq 1 ]; then
        printf '{"ok":true,"target":"%s","reachable":%s,"avg_rtt_ms":%s,"packet_loss_pct":%s}\n' \
            "$(json_escape "$target")" \
            "$reachable" \
            "$avg_rtt" \
            "$loss"
    else
        echo "target=${target}"
        echo "reachable=${reachable}"
        echo "avg_rtt_ms=${avg_rtt}"
        echo "packet_loss_pct=${loss}"
    fi
}

cmd_iperf3_server() {
    local bind="" port="5201" timeout_sec="30" json_mode=0

    while [ "$#" -gt 0 ]; do
        case "$1" in
            --bind)
                [ "$#" -ge 2 ] || json_fail "$json_mode" "--bind requires a value"
                bind="$2"; shift 2 ;;
            --port)
                [ "$#" -ge 2 ] || json_fail "$json_mode" "--port requires a value"
                port="$2"; shift 2 ;;
            --timeout)
                [ "$#" -ge 2 ] || json_fail "$json_mode" "--timeout requires a value"
                timeout_sec="$2"; shift 2 ;;
            --json)
                json_mode=1; shift ;;
            *)
                json_fail "$json_mode" "unknown option: $1" ;;
        esac
    done

    command -v iperf3 >/dev/null 2>&1 || json_fail "$json_mode" "iperf3 is not installed"
    [[ "$bind" =~ ^[0-9a-fA-F.:]+$ ]] || json_fail "$json_mode" "invalid bind IP: '$bind'"
    is_uint "$port" && [ "$port" -ge 1024 ] && [ "$port" -le 65535 ] || json_fail "$json_mode" "invalid port: '$port'"
    is_uint "$timeout_sec" && [ "$timeout_sec" -ge 5 ] && [ "$timeout_sec" -le 300 ] || json_fail "$json_mode" "invalid timeout: '$timeout_sec'"

    local err_log="/tmp/awg-iperf3-${port}.log"
    rm -f "$err_log"

    nohup timeout "${timeout_sec}s" iperf3 -s -1 -B "$bind" -p "$port" </dev/null >/dev/null 2>"$err_log" &
    local pid=$!
    sleep 0.25

    if ! kill -0 "$pid" 2>/dev/null; then
        local err_msg=""
        if [ -f "$err_log" ]; then
            err_msg="$(tr '\r\n' ' ' < "$err_log" | sed 's/  */ /g')"
            rm -f "$err_log"
        fi
        [ -n "$err_msg" ] || err_msg="iperf3 server exited immediately"
        json_fail "$json_mode" "failed to start iperf3 server on ${bind}:${port}: ${err_msg}"
    fi

    rm -f "$err_log"
    if [ "$json_mode" -eq 1 ]; then
        printf '{"ok":true,"pid":%s,"bind":"%s","port":%s,"timeout_sec":%s}\n' \
            "$pid" \
            "$(json_escape "$bind")" \
            "$port" \
            "$timeout_sec"
    else
        echo "pid=${pid}"
        echo "bind=${bind}"
        echo "port=${port}"
        echo "timeout_sec=${timeout_sec}"
    fi
}

cmd_iperf3_client() {
    local target="" bind="" port="5201" protocol="tcp" direction="forward"
    local duration="5" length="" bitrate="" parallel="1" json_mode=0

    while [ "$#" -gt 0 ]; do
        case "$1" in
            --target)
                [ "$#" -ge 2 ] || json_fail "$json_mode" "--target requires a value"
                target="$2"; shift 2 ;;
            --bind)
                [ "$#" -ge 2 ] || json_fail "$json_mode" "--bind requires a value"
                bind="$2"; shift 2 ;;
            --port)
                [ "$#" -ge 2 ] || json_fail "$json_mode" "--port requires a value"
                port="$2"; shift 2 ;;
            --protocol)
                [ "$#" -ge 2 ] || json_fail "$json_mode" "--protocol requires a value"
                protocol="$2"; shift 2 ;;
            --direction)
                [ "$#" -ge 2 ] || json_fail "$json_mode" "--direction requires a value"
                direction="$2"; shift 2 ;;
            --duration)
                [ "$#" -ge 2 ] || json_fail "$json_mode" "--duration requires a value"
                duration="$2"; shift 2 ;;
            --length)
                [ "$#" -ge 2 ] || json_fail "$json_mode" "--length requires a value"
                length="$2"; shift 2 ;;
            --bitrate)
                [ "$#" -ge 2 ] || json_fail "$json_mode" "--bitrate requires a value"
                bitrate="$2"; shift 2 ;;
            --parallel)
                [ "$#" -ge 2 ] || json_fail "$json_mode" "--parallel requires a value"
                parallel="$2"; shift 2 ;;
            --json)
                json_mode=1; shift ;;
            *)
                json_fail "$json_mode" "unknown option: $1" ;;
        esac
    done

    command -v iperf3 >/dev/null 2>&1 || json_fail "$json_mode" "iperf3 is not installed"
    [[ "$target" =~ ^[0-9a-fA-F.:]+$ ]] || json_fail "$json_mode" "invalid target IP: '$target'"
    if [ -n "$bind" ]; then
        [[ "$bind" =~ ^[0-9a-fA-F.:]+$ ]] || json_fail "$json_mode" "invalid bind IP: '$bind'"
    fi
    is_uint "$port" && [ "$port" -ge 1024 ] && [ "$port" -le 65535 ] || json_fail "$json_mode" "invalid port: '$port'"
    [[ "$protocol" == "tcp" || "$protocol" == "udp" ]] || json_fail "$json_mode" "invalid protocol: '$protocol'"
    [[ "$direction" == "forward" || "$direction" == "reverse" || "$direction" == "bidir" ]] || json_fail "$json_mode" "invalid direction: '$direction'"
    is_uint "$duration" && [ "$duration" -ge 1 ] && [ "$duration" -le 60 ] || json_fail "$json_mode" "invalid duration: '$duration'"
    is_uint "$parallel" && [ "$parallel" -ge 1 ] && [ "$parallel" -le 16 ] || json_fail "$json_mode" "invalid parallel streams: '$parallel'"
    if [ -n "$length" ] && [[ ! "$length" =~ ^[0-9]+[KMGkmg]?$ ]]; then
        json_fail "$json_mode" "invalid packet length: '$length'"
    fi
    if [ -n "$bitrate" ] && [[ ! "$bitrate" =~ ^[0-9]+(\.[0-9]+)?[KMGkmg]?$ ]]; then
        json_fail "$json_mode" "invalid bitrate: '$bitrate'"
    fi

    local -a args=(iperf3 -c "$target" -p "$port" -t "$duration" -P "$parallel" --connect-timeout 5000)
    [ "$json_mode" -eq 1 ] && args+=(-J)
    [ -n "$bind" ] && args+=(-B "$bind")
    [ "$protocol" == "udp" ] && args+=(-u)
    if [ "$direction" == "reverse" ]; then
        args+=(-R)
    elif [ "$direction" == "bidir" ]; then
        args+=(--bidir)
    fi
    [ -n "$length" ] && args+=(-l "$length")
    [ -n "$bitrate" ] && args+=(-b "$bitrate")

    local hard_timeout=$((duration + 25))
    local err_file=""
    err_file="$(mktemp)"
    local out=""
    local err_out=""
    local rc=0
    out="$(timeout "${hard_timeout}s" "${args[@]}" 2>"$err_file")" || rc=$?
    if [ -f "$err_file" ]; then
        err_out="$(cat "$err_file")"
        rm -f "$err_file"
    fi

    local trimmed_start=""
    trimmed_start="$(printf '%s' "$out" | sed -n '1{s/^[[:space:]]*//;p;}')"
    if [ "$json_mode" -eq 1 ]; then
        if [[ "$trimmed_start" == \{* ]] || printf '%s' "$out" | grep -qE '"end"|"error"'; then
            printf '%s\n' "$out"
            if printf '%s' "$out" | grep -q '"end"'; then
                exit 0
            fi
            exit "$rc"
        fi
        local err_msg="$err_out"
        [ -n "$err_msg" ] || err_msg="$out"
        [ -n "$err_msg" ] || err_msg="iperf3 client failed with exit code ${rc}"
        json_fail 1 "$err_msg"
    else
        printf '%s\n' "$out"
        if [ -n "$err_out" ]; then
            printf '%s\n' "$err_out" >&2
        fi
        exit "$rc"
    fi
}

cmd="${1:-status}"

case "$cmd" in
    -v|--version)
        echo "awg-master ${SCRIPT_VERSION}"
        ;;
    -h|--help)
        usage
        ;;
    status)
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
    ping)
        shift || true
        if [ "$#" -eq 0 ]; then
            echo "awg-master OK"
            echo "version=${SCRIPT_VERSION}"
            echo "effective_user=$(whoami)"
            echo "sudo_user=${SUDO_USER:-none}"
            echo "hostname=$(hostname)"
        else
            cmd_ping_target "$@"
        fi
        ;;
    info)
        shift || true
        cmd_info "$@"
        ;;
    self-update)
        shift || true
        cmd_self_update "$@"
        ;;
    wg)
        shift || true
        cmd_wg "$@"
        ;;
    awg)
        shift || true
        cmd_awg "$@"
        ;;
    route)
        shift || true
        cmd_route "$@"
        ;;
    iperf3-server)
        shift || true
        cmd_iperf3_server "$@"
        ;;
    iperf3-client)
        shift || true
        cmd_iperf3_client "$@"
        ;;
    *)
        echo "Error: unknown command '$cmd'" >&2
        usage >&2
        exit 1
        ;;
esac
