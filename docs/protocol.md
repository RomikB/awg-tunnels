# awg-tunnels Master Script Protocol

Contract between the desktop client (`AwgTunnels.Core` / `AwgTunnels.UI`) and the privileged Linux script `/usr/local/sbin/awg-master` (`scripts/awg-master.sh`).

## Execution & Security Model

- Owner: `root:root`, mode `0700` (executable **only** through `sudo`).
- Sudoers rule (`/etc/sudoers.d/awg-tunnels`, mode `0440`):
  ```sudoers
  <user> ALL=(root) NOPASSWD: /usr/local/sbin/awg-master
  ```
- Client executes commands non-interactively via SSH:
  ```bash
  sudo -n /usr/local/sbin/awg-master <command> [args...]
  ```
- JSON commands return a single-line JSON object on `stdout` with `"ok": true|false`. On error, `"ok": false` and `"error": "<message>"` are printed and the script exits with a non-zero status code.

---

## Commands (Implemented in `0.9.0`)

### `--version` / `-v`
Prints `awg-master <version>`.

### `status` / `ping` (no args)
Prints human-readable health diagnostics (`version`, `effective_user`, `sudo_user`, `hostname`).

### `info --json`
Collects host metadata, installed tool availability, and the server's WireGuard public key (if `/etc/wireguard/server.key` already exists and `wg` is available).

```json
{
  "ok": true,
  "version": "0.9.0",
  "hostname": "de1",
  "os": "Ubuntu 24.04.5 LTS",
  "kernel": "6.8.0-45-generic",
  "tools": {
    "wg": true,
    "wg_quick": true,
    "awg": true,
    "awg_quick": true,
    "iperf3": false,
    "nft": true,
    "ip": true
  },
  "wg_public_key": "xK9a...=",
  "awg_public_key": "zP2m...=",
  "awg_version": "amneziawg-tools v3.1...",
  "default_wan_v4": "eth0",
  "default_wan_v6": "eth0"
}
```

### `self-update [--ref <ref>] [--repo <owner/repo>] --json`
Downloads `scripts/awg-master.sh` from GitHub, strips `\r`, checks `#!` shebang, validates syntax with `bash -n`, and atomically replaces `/usr/local/sbin/awg-master` (`root:root`, `0700`).

```json
{
  "ok": true,
  "previous_version": "0.8.0",
  "new_version": "0.9.0"
}
```

### `wg key-ensure --json`
Ensures the server has a single shared WireGuard private key at `/etc/wireguard/server.key` (`root:root`, mode `0600`) and matching public key at `/etc/wireguard/server.pub` (`root:root`, mode `0644`). The private key never leaves the server.

```json
{
  "ok": true,
  "created": true,
  "public_key": "xK9a...="
}
```

### `wg create [options] --json`
Requires `wireguard-tools` (`wg` and `wg-quick`) to be installed by the user (does **not** auto-install). Creates `/etc/wireguard/<iface>.conf` (`0600`), runs `wg-quick up <iface>` (removing the config if startup fails), and enables `wg-quick@<iface>`.

Options: `--iface`, `--ipv4`, `--ipv6`, `[--peer-pubkey]`, `[--peer-ipv4]`, `[--peer-ipv6]`, `[--listen-port]`, `[--endpoint]`, `[--keepalive]`, `[--transit]`, `[--force]`, `[--json]`.

When `--peer-pubkey` is omitted, only the `[Interface]` section is written and brought up so the caller can read the interface's real `public_key` before attaching the peer via `wg set-peer` (used for uniform two-phase tunnel creation across Linux and MikroTik).

When `--transit` is specified, `Table = off` is added to `[Interface]` and `AllowedIPs = 0.0.0.0/0, ::/0` is set in `[Peer]` (`--peer-ipv4`/`--peer-ipv6` become optional). Local `/30` and `/126` kernel routes from `Address` remain in `main`, so server-to-server `ping` and `iperf3` continue working.

```json
{
  "ok": true,
  "iface": "wg-nl1-4o1",
  "listen_port": 51820,
  "public_key": "xK9a...=",
  "transit": false
}
```

### `wg set-peer --iface <name> --peer-pubkey <key> [--peer-ipv4 <cidr>] [--peer-ipv6 <cidr>] [--endpoint <host:port>] [--keepalive <sec>] [--transit] --json`
Replaces the `[Peer]` section of an existing WireGuard interface and applies it live via `wg syncconf` (added in `0.9.0`). Rolls back the previous config if `wg syncconf` / `wg-quick up` fails.

```json
{
  "ok": true,
  "iface": "wg-nl1-4o1",
  "peer_public_key": "mP2q...=",
  "reloaded_live": true
}
```

### `wg set-transit --iface <name> --enabled true|false [--peer-ipv4 <cidr>] [--peer-ipv6 <cidr>] --json`
Toggles transit mode (`Table = off`, `AllowedIPs = 0.0.0.0/0, ::/0`) on an existing WireGuard interface without losing keys or `ListenPort`. When disabling (`--enabled false`), `--peer-ipv4` and `--peer-ipv6` are required to restore narrow `AllowedIPs`. Rolls back the previous config if `wg-quick up` fails.

```json
{
  "ok": true,
  "iface": "wg-nl1-4o1",
  "transit": true,
  "changed": true
}
```

### `wg ingress-sync --iface <name> --ipv4 <gw/24> --ipv6 <gw/64> --listen-port <port> [--peers-b64 <b64>|--peers-stdin] --json`
Creates or updates an ingress WireGuard hub interface (`/etc/wireguard/<iface>.conf`, `0600`). Peer list is supplied via `--peers-b64` or `stdin`, one peer per line (no `jq` required):

```text
<pubkey> <ipv4/32> <ipv6/128> [endpoint=<host:port>] [keepalive=<sec>] [extra_allowed=<cidr1,cidr2>] [psk=<base64>]
```

The optional `endpoint=`, `keepalive=`, and `extra_allowed=` tokens are reserved for future outbound-initiated (`OutboundInitiator`) ingress nodes. The optional `psk=` token (32-byte Base64, added in `0.8.0`) writes `PresharedKey = <base64>` into `[Peer]`. If the interface is already up with the same `Address` and `ListenPort`, peers are applied live via `wg syncconf` without dropping active sessions (`"reloaded_live": true`). Otherwise `wg-quick up` is run and `wg-quick@<iface>` is enabled.

```json
{
  "ok": true,
  "iface": "wg-in-1",
  "listen_port": 51850,
  "public_key": "xK9a...=",
  "peer_count": 3,
  "reloaded_live": true
}
```

### `route sync [--manifest-b64 <b64>] --json`
Declaratively replaces `awg-tunnels` L3 PBR routing state using a text manifest passed via `--manifest-b64` or `stdin`:

```text
RETURN <cidr> <iface>
FORWARD <cidr> <next_iface> <table_id 200-299> <prio 10100-10999>
EXIT <cidr> <wan_iface|auto>
MSS <on|off>
```

Writes `/etc/sysctl.d/99-awg-tunnels.conf` (`ip_forward=1`, `ipv6.conf.all.forwarding=1`, `rp_filter=2` on involved WG interfaces), rebuilds `ip -4/-6 rule` (`prio 10050` for `table 190` RETURN routes, `prio 10100..10999` for `table 200..299` FORWARD routes), atomically recreates isolated `nftables` `table inet awg_tunnels` (TCP MSS clamping, cross-subnet isolation, IPv4/IPv6 NAT masquerade on Exit), persists `/etc/awg-tunnels/routing.conf` (`0600`), and enables `awg-routing.service`. Returns soft `warnings` when IPv6 default route is missing or UFW has `DEFAULT_FORWARD_POLICY!=ACCEPT`.

```json
{
  "ok": true,
  "return_count": 4,
  "forward_count": 2,
  "exit_count": 2,
  "mss": true,
  "warnings": []
}
```

### `route apply --json`
Re-applies persisted `/etc/awg-tunnels/routing.conf` in soft mode (missing WG interfaces are skipped with warnings). Executed by `awg-routing.service` on boot.

### `route status --json`
Returns current kernel forwarding flags, `nftables` table presence, `awg-routing.service` state, `ip rule` counts, detected WAN interfaces, and UFW/IPv6 warnings.

```json
{
  "ok": true,
  "has_config": true,
  "ip_forward_v4": true,
  "ip_forward_v6": true,
  "nft_table_present": true,
  "service_enabled": true,
  "rule_count_v4": 2,
  "rule_count_v6": 2,
  "default_wan_v4": "eth0",
  "default_wan_v6": "eth0",
  "warnings": []
}
```

### `route clear --json`
Removes all `ip -4/-6 rule` entries at priorities `10050` and `10100..10999`, flushes routing tables `190` and referenced `200..299`, deletes `table inet awg_tunnels`, removes `/etc/awg-tunnels/routing.conf`, and disables `awg-routing.service`.

```json
{
  "ok": true,
  "cleared": true
}
```

### `wg delete --iface <name> --json`
Idempotently stops `wg-quick down <iface>`, deletes the link if present, disables `wg-quick@<iface>`, and removes `/etc/wireguard/<iface>.conf`.

```json
{
  "ok": true,
  "iface": "wg-nl1-4o1",
  "deleted": true
}
```

### `wg status --json`
Parses `wg show all dump` into JSON **without** exposing private keys.

```json
{
  "ok": true,
  "wg_installed": true,
  "interfaces": [
    {
      "iface": "wg-nl1-4o1",
      "public_key": "xK9a...=",
      "listen_port": 51820,
      "peers": [
        {
          "public_key": "mP2q...=",
          "endpoint": "5.6.7.8:51820",
          "allowed_ips": "10.200.0.2/32,fd42:1a2b:3c4d:1::2/128",
          "latest_handshake_unix": 1766090000,
          "rx_bytes": 12345,
          "tx_bytes": 67890,
          "keepalive": 25
        }
      ]
    }
  ]
}
```

### `ping --target <ip> [--count <n>] [--timeout <sec>] --json`
Pings an IPv4 or IPv6 address (auto-selects `-4` or `-6`).

```json
{
  "ok": true,
  "target": "10.200.0.2",
  "reachable": true,
  "avg_rtt_ms": 21.4,
  "packet_loss_pct": 0
}
```

---

### `iperf3-server --bind <ip> [--port <port>] [--timeout <sec>] --json`
Starts a detached one-shot `iperf3 -s -1` bound strictly to the internal tunnel IP, auto-terminating after 1 test or `<timeout>` seconds.

```json
{
  "ok": true,
  "pid": 12345,
  "bind": "10.200.0.2",
  "port": 5201,
  "timeout_sec": 30
}
```

### `iperf3-client --target <ip> [--bind <ip>] [--port <port>] [--protocol tcp|udp] [--direction forward|reverse|bidir] [--duration <sec>] [--length <size>] [--bitrate <rate>] [--parallel <n>] --json`
Runs `iperf3 -c ... -J` bound to the local tunnel IP and prints the native `iperf3` JSON result (or `{"ok":false,"error":"..."}` on launch error).

---

## AmneziaWG Ingress Commands (Updated in `0.8.0`)

### `awg key-ensure --json`
Ensures the server has a single shared AmneziaWG private key at `/etc/amnezia/amneziawg/server.key` (`root:root`, mode `0600`) and matching public key at `/etc/amnezia/amneziawg/server.pub` (`0644`). The private key never leaves the server.

### `awg ingress-sync --iface <name> --ipv4 <gw/24> --ipv6 <gw/64> --listen-port <port> --s1 <n> --s2 <n> --s3 <n> --s4 <n> --h1 <val|min-max> --h2 <val|min-max> --h3 <val|min-max> --h4 <val|min-max> [--jc <n> --jmin <n> --jmax <n>] [--header-protection-key <b64>] [--random-trailers on|off] [--disable-cookies on|off] [--content-padding-addition <uint|min-max>] [--peers-b64 <b64>|--peers-stdin] --json`
Creates or updates an ingress **AmneziaWG 2.0 / 3.1** hub interface (`/etc/amnezia/amneziawg/<iface>.conf`, `0600`). Legacy AWG 1.0 is not supported (`S3`/`S4` are required).

- `--jc`, `--jmin`, `--jmax` are **optional** (for inbound ingress nodes the desktop client does not send them or `I1..I5` to the server; they are applied only in client `.conf` / QR with optional per-device overrides). If any of the three is passed, all three are validated (`1 <= Jc <= 128`, `1 <= Jmin < Jmax <= 1280`).
- Validates `0 <= S1,S3 <= 1132`, `0 <= S2,S4 <= 1188`, `S1 + 56 != S2`, pairwise disjoint `H1..H4` values or `min-max` ranges.
- When `--header-protection-key` is provided (AWG 3.1), `S1..S4` must be `>= 12` and `H1..H4` may be `>= 1` (recommended `1, 2, 3, 4`). Otherwise (AWG 2.0), `H1..H4` must be `>= 5`.
- Optional AWG 3.1 server flags: `--random-trailers <on|off>` (accepts `on|off|true|false|1|0`, written as `RandomTrailers = on` when enabled; must match on clients), `--disable-cookies <on|off>` (server-only active-probing protection, written as `DisableCookies = on` when enabled), `--content-padding-addition <uint|min-max>` (`0..1280`).
- If the interface is already up and its entire `[Interface]` section matches unchanged, peers are applied live via `awg syncconf` (`"reloaded_live": true`); otherwise `awg-quick down/up` is run.

### `awg delete --iface <name> --json`
Idempotently stops `awg-quick down <iface>`, deletes the link if present, disables `awg-quick@<iface>`, and removes `/etc/amnezia/amneziawg/<iface>.conf`.

### `awg status --json`
Parses `awg show all dump` into JSON **without** exposing private keys. Because `awg show all dump` appends obfuscation columns to interface header lines, headers are detected by interface name change rather than fixed column count.

```json
{
  "ok": true,
  "awg_installed": true,
  "interfaces": [
    {
      "iface": "awg-in-1",
      "public_key": "zP2m...=",
      "listen_port": 51855,
      "peers": []
    }
  ]
}
```

---

## Planned Commands (Inter-server AmneziaWG Tunnels)

- `awg create ... --s1 <n> --s2 <n> --s3 <n> --s4 <n> --h1 <val> --h2 <val> --h3 <val> --h4 <val> [--jc <n> --jmin <n> --jmax <n>] [--header-protection-key <b64>] [--random-trailers on|off] [--disable-cookies on|off] [--content-padding-addition <uint|min-max>] [--transit] --json`
- `awg set-transit --iface <name> --enabled true|false [--peer-ipv4 <cidr>] [--peer-ipv6 <cidr>] --json`

---

## Addressing & Naming Conventions

- **Interface naming (≤ 15 chars, Linux `IFNAMSIZ - 1`):**
  ```text
  <proto>-<peer_slug>-<af><dir><idx>
  ```
  - `<proto>`: `wg` or `awg`
  - `<peer_slug>`: remote server slug (`^[a-z][a-z0-9]{1,4}$`, e.g., `de1`, `s105`)
  - `<af>`: `4` (IPv4 endpoint), `6` (IPv6 endpoint), or `d` (domain name endpoint)
  - `<dir>`: role of this host — `o` (outbound initiator), `i` (inbound listener), `b` (bidirectional)
  - `<idx>`: `1`, `2`, `3`, … for parallel tunnels with the same peer/transport/direction

- **Internal addressing (always dual-stack):**
  - Inter-server IPv4 pool: default `10.200.0.0/16`, `/30` per tunnel (16,384 tunnels). Side A = `.1/30`, Side B = `.2/30`.
  - Inter-server IPv6 pool: independent random RFC 4193 ULA prefix `fdXX:XXXX:XXXX:XX00::/56` (expandable to `/52`), one dedicated `/64` per tunnel (`::1/126`, `::2/126`).
  - Ingress IPv4 pool: default `10.210.0.0/16`, `/24` per ingress node (gateway `.1/24`, clients `.2/32 .. .254/32`).
  - Ingress IPv6 pool: independent random RFC 4193 ULA prefix `fdXX:XXXX:XXXX:XX00::/56`, `/64` per ingress node (starting at `:01::/64`, gateway `::1/64`, clients `::2/128 .. ::fe/128`).
  - Ingress interface naming: `<proto>-in-<N>` (e.g., `wg-in-1`, `awg-in-1`, ≤ 15 chars).
  - `AllowedIPs`: tunnel peer addresses only (`<peer_ipv4>/32, <peer_ipv6>/128`) in standard mode, or `0.0.0.0/0, ::/0` with `Table = off` in transit mode.

---

## MikroTik Relay Agent (`scripts/awg-master-mikrotik.py`)

For `ServerBackend.MikroTik`, the client connects via SSH to a Gentoo Linux relay host and executes `/usr/local/sbin/awg-master-mikrotik` (`root:root`, `0700`, Python 3.12+ stdlib only, no `venv`).

- Reads MikroTik plain HTTP REST API credentials from `/etc/awg-tunnels/mikrotik.conf` (`root:root`, `0600`).
- Implements the same CLI/JSON contract for `status`, `info`, `self-update`, `wg key-ensure|create|set-peer|set-transit|ingress-sync|delete|status`, `route sync|apply|status|clear`, and `ping`.
- `info --json` only returns `wg_public_key` from interfaces tagged `awg-tunnels:...` (never unmanaged user interfaces).
- Tags every created RouterOS object with `comment="awg-tunnels:..."` so existing router rules are never modified or deleted.
- Manages one UDP `input` `accept` firewall rule per address family (`ip/firewall/filter`, `ipv6/firewall/filter`) tagged `comment="awg-tunnels:fw:wg-in"`: created before the last active non-dynamic `drop`/`reject` rule in `chain=input` when a listening port (`listen_port > 0`) is created, updated in-place via comma-separated `dst-port` on add/change/delete, and set to `disabled=true` (keeping the rule) when no ports remain. Not touched by `route sync` / `route clear`.
- `wg ingress-sync` accepts optional `--no-firewall` (added in `0.9.2`): skips adding the interface's port to `awg-tunnels:fw:wg-in` and tags the RouterOS interface with `comment="awg-tunnels:iface:<iface>:nofw"` so `wg delete` and port reference checks ignore it. Switching an existing interface to/from `--no-firewall` removes/adds its port in `awg-tunnels:fw:wg-in`.
- WireGuard peers without an endpoint (incoming peers in `wg ingress-sync` and listener-side `wg set-peer`/`wg create`) are created/updated with `responder="true"` (`"false"` when an endpoint is configured; added in `0.9.3`).
- `route sync` (updated in `0.9.4`) groups managed client subnets into `address-list` `awg-tunnels-clients` (`ip/firewall/address-list`, `ipv6/firewall/address-list`) and outgoing `FORWARD`/`EXIT` interfaces into `interface/list` `awg-tunnels-out`, then inserts one collapsed `awg-tunnels:route:isolate` (`drop`, `src-address-list` → `dst-address-list`) followed by one `awg-tunnels:route:fwd-allow` (`accept`, `src-address-list` → `out-interface-list`) before the last active non-dynamic `drop`/`reject` rule in `chain=forward` for both IPv4 and IPv6. All lists/members/rules carry `comment="awg-tunnels:route:..."` and are cleaned by `route clear` / `route sync`.
- When active non-dynamic `mark-routing` rules exist in `chain=prerouting` of `ip/firewall/mangle` or `ipv6/firewall/mangle`, `route sync` (added in `0.9.5`) creates missing `action=accept` bypass rules for `src-address-list=awg-tunnels-clients` (`comment="awg-tunnels:fw:mangle-bypass-src"`) and `dst-address-list=awg-tunnels-clients` (`comment="awg-tunnels:fw:mangle-bypass-dst"`) at the top of `prerouting`. Existing rules are never edited, moved, or deleted by `route sync`/`route clear` so users can tune or reposition them.
- `info --json` returns `"platform": "mikrotik"` with `tools.awg = false`, `tools.awg_quick = false`, and `tools.iperf3` detected dynamically on the Gentoo relay host (`shutil.which("iperf3")`).
- `iperf3-client` (added in `0.9.6`) runs `iperf3 -c` from the Gentoo relay host over **IPv4 only** without disturbing existing router routes: creates temporary `/32 -> /32` rules tagged `comment="awg-tunnels:bench:<id>"` (mangle `prerouting` bypass if active `mark-routing` exists, `routing/rule` to `main`, `forward` accept pair before the last active `drop`/`reject`, and `src-nat` to the MikroTik tunnel IP), adds a temporary `/32` host route on Gentoo when needed, and removes everything in `finally` (plus cleans orphaned `awg-tunnels:bench:` rules before each run and handles `SIGTERM`/`SIGINT`/`SIGHUP`).
- `awg *` and `iperf3-server` return JSON errors (`"ok": false`).
- Bootstrapped on Gentoo with `scripts/init-mikrotik.sh` (no package installation; preserves existing `/usr/local/sbin/awg-master` permission in `/etc/sudoers.d/awg-tunnels`).
