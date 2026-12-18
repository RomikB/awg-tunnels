# awg-tunnels Master Script Protocol

Contract between the desktop client (`AwgTunnels.Core` / `AwgTunnels.UI`) and the privileged Linux script `/usr/local/sbin/awg-master` (`scripts/awg-master.sh`).

## Execution & Security Model

- Owner: `root:root`, mode `0700` (executable **only** through `sudo`).
- Sudoers rule (`/etc/sudoers.d/awg-tunnels`, mode `0440`):
  ```sudoers
  Defaults:<user> !requiretty
  <user> ALL=(root) NOPASSWD: /usr/local/sbin/awg-master
  ```
- Client executes commands non-interactively via SSH:
  ```bash
  sudo -n /usr/local/sbin/awg-master <command> [args...]
  ```
- JSON commands return a single-line JSON object on `stdout` with `"ok": true|false`. On error, `"ok": false` and `"error": "<message>"` are printed and the script exits with a non-zero status code.

---

## Stage 1 Commands (Implemented in `0.2.0`)

### `--version` / `-v`
Prints `awg-master <version>`.

### `status` / `ping`
Prints human-readable stub/health diagnostics (`version`, `effective_user`, `sudo_user`, `hostname`, optional extra `args`).

### `info --json`
Collects host metadata, installed tool availability, and the server's WireGuard public key (if `/etc/wireguard/server.key` already exists and `wg` is available).

Response:
```json
{
  "ok": true,
  "version": "0.2.0",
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
If no WireGuard key exists yet on the server (or `wg` is missing), `"wg_public_key"` is `null`.

### `wg key-ensure --json`
Ensures the server has a single shared WireGuard private key at `/etc/wireguard/server.key` (`root:root`, mode `0600`) and matching public key at `/etc/wireguard/server.pub` (`root:root`, mode `0644`). The private key never leaves the server.

Success response:
```json
{
  "ok": true,
  "created": true,
  "public_key": "xK9a...="
}
```
Error response (exit code `1`):
```json
{
  "ok": false,
  "error": "wireguard-tools (wg) is not installed"
}
```

---

## Planned Commands (Stages 2–4)

### Stage 2: WireGuard Tunnels
- `wg create --iface <name> --ipv4 <addr/30> --ipv6 <addr/126> --peer-pubkey <key> --peer-ipv4 <ip/32> --peer-ipv6 <ip/128> [--listen-port <port>] [--endpoint <host:port>] [--keepalive <sec>] --json`
- `wg delete --iface <name> --json`
- `wg status --json`
- `ping --target <tunnel-ip> [--count <n>] --json`

### Stage 3: AmneziaWG Tunnels
- `awg key-ensure --json`
- `awg create ... --jc <n> --jmin <n> --jmax <n> --s1 <n> --s2 <n> --h1 <n> --h2 <n> --h3 <n> --h4 <n> --json`
- `awg delete --iface <name> --json`
- `awg status --json`

### Stage 4: Throughput Testing (`iperf3`)
- `iperf3-server --bind <tunnel-ip> --port <port> --timeout <sec> --json`
- `iperf3-client --target <tunnel-ip> --bind <tunnel-ip> --port <port> [protocol/direction/length/rate flags] --json`

---

## Addressing & Naming Conventions

- **Interface naming (≤ 15 chars, Linux `IFNAMSIZ - 1`):**
  ```text
  <proto>-<peer_slug>-<af><dir><idx>
  ```
  - `<proto>`: `wg` or `awg`
  - `<peer_slug>`: remote server slug (`^[a-z][a-z0-9]{1,4}$`, e.g., `de1`, `s105`)
  - `<af>`: `4` (IPv4 outer transport) or `6` (IPv6 outer transport)
  - `<dir>`: role of this host — `o` (outbound initiator), `i` (inbound listener), `b` (bidirectional)
  - `<idx>`: `1`, `2`, `3`, … for parallel tunnels with the same peer/transport/direction

- **Internal addressing (always dual-stack):**
  - IPv4 pool: default `10.200.0.0/16`, `/30` per tunnel (16,384 tunnels). Side A = `.1/30`, Side B = `.2/30`.
  - IPv6 pool: random RFC 4193 ULA prefix `fdXX:XXXX:XXXX::/48`, `/126` per tunnel (`<prefix>:<idx+1 hex>::1/126`, `::2/126`, 65,535 tunnels).
  - `AllowedIPs`: tunnel peer addresses only (`<peer_ipv4>/32, <peer_ipv6>/128`).
