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

## Stage 1–2 & 4 Commands (Implemented in `0.4.0`)

### `--version` / `-v`
Prints `awg-master <version>`.

### `status` / `ping` (no args)
Prints human-readable health diagnostics (`version`, `effective_user`, `sudo_user`, `hostname`).

### `info --json`
Collects host metadata, installed tool availability, and the server's WireGuard public key (if `/etc/wireguard/server.key` already exists and `wg` is available).

```json
{
  "ok": true,
  "version": "0.3.0",
  "hostname": "de1",
  "os": "Ubuntu 24.04.5 LTS",
  "kernel": "6.8.0-45-generic",
  "tools": {
    "wg": true,
    "wg_quick": true,
    "awg": false,
    "iperf3": false
  },
  "wg_public_key": "xK9a...="
}
```

### `self-update [--ref <ref>] [--repo <owner/repo>] --json`
Downloads `scripts/awg-master.sh` from GitHub, strips `\r`, checks `#!` shebang, validates syntax with `bash -n`, and atomically replaces `/usr/local/sbin/awg-master` (`root:root`, `0700`).

```json
{
  "ok": true,
  "previous_version": "0.2.0",
  "new_version": "0.3.0"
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

Options: `--iface`, `--ipv4`, `--ipv6`, `--peer-pubkey`, `--peer-ipv4`, `--peer-ipv6`, `[--listen-port]`, `[--endpoint]`, `[--keepalive]`, `[--force]`, `[--json]`.

```json
{
  "ok": true,
  "iface": "wg-nl1-4o1",
  "listen_port": 51820,
  "public_key": "xK9a...="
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

## Planned Commands (Stage 3)

### Stage 3: AmneziaWG Tunnels
- `awg key-ensure --json`
- `awg create ... --jc <n> --jmin <n> --jmax <n> --s1 <n> --s2 <n> --h1 <n> --h2 <n> --h3 <n> --h4 <n> --json`
- `awg delete --iface <name> --json`
- `awg status --json`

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
  - IPv4 pool: default `10.200.0.0/16`, `/30` per tunnel (16,384 tunnels). Side A = `.1/30`, Side B = `.2/30`.
  - IPv6 pool: random RFC 4193 ULA prefix `fdXX:XXXX:XXXX::/48`, `/126` per tunnel (`<prefix>:<idx+1 hex>::1/126`, `::2/126`, 65,535 tunnels).
  - `AllowedIPs`: tunnel peer addresses only (`<peer_ipv4>/32, <peer_ipv6>/128`).
