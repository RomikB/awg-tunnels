#!/usr/bin/env bash
set -euo pipefail

readonly SCRIPT_VERSION="0.4.1"
readonly SELF_PATH="/usr/local/sbin/awg-master"
readonly DEFAULT_REPO="RomikB/awg-tunnels"
readonly DEFAULT_REF="main"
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
  status                 Show health status and execution context
  ping --target <ip> [--count <n>] [--timeout <sec>] [--json]
                         Ping an IPv4 or IPv6 address and return RTT/loss
  info [--json]          Print host OS, kernel, tool availability, and WG public key
  self-update [--ref <ref>] [--repo <owner/repo>] [--json]
                         Download, validate (bash -n), and replace /usr/local/sbin/awg-master
  wg key-ensure [--json] Ensure server WireGuard keypair exists and return public key
  wg create [options]    Create /etc/wireguard/<iface>.conf, bring up & enable wg-quick@<iface>
  wg delete --iface <name> [--json]
                         Bring down, disable, and delete WireGuard interface config
  wg status [--json]     Return live status of all WireGuard interfaces (no private keys)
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
    local listen_port="" endpoint="" keepalive="25" force=0 json_mode=0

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
    [ -n "$peer_pubkey" ] || json_fail "$json_mode" "--peer-pubkey is required"
    [ -n "$peer_ipv4" ] || json_fail "$json_mode" "--peer-ipv4 is required"
    [ -n "$peer_ipv6" ] || json_fail "$json_mode" "--peer-ipv6 is required"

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

    {
        echo "[Interface]"
        echo "PrivateKey = ${priv_key}"
        echo "Address = ${ipv4}, ${ipv6}"
        if [ -n "$listen_port" ]; then
            echo "ListenPort = ${listen_port}"
        fi
        echo ""
        echo "[Peer]"
        echo "PublicKey = ${peer_pubkey}"
        echo "AllowedIPs = ${peer_ipv4}, ${peer_ipv6}"
        if [ -n "$endpoint" ]; then
            echo "Endpoint = ${endpoint}"
        fi
        if [ -n "$keepalive" ] && [ "$keepalive" -gt 0 ]; then
            echo "PersistentKeepalive = ${keepalive}"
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

    if [ "$json_mode" -eq 1 ]; then
        printf '{"ok":true,"iface":"%s","listen_port":%s,"public_key":"%s"}\n' \
            "$(json_escape "$iface")" \
            "$actual_port" \
            "$(json_escape "$ENSURED_PUBKEY")"
    else
        echo "created=${iface}"
        echo "listen_port=${actual_port}"
        echo "public_key=${ENSURED_PUBKEY}"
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
