# awg-tunnels

Tunnels creator and manager (desktop client in C# / Avalonia UI + privileged Linux master script).

## Repository structure

```text
awg-tunnels/
├── .gitattributes          # Enforces LF line endings for *.sh scripts
├── AGENTS.md               # Architecture overview and guidelines for contributors/agents
├── docs/
│   ├── protocol.md         # Master script JSON contract & addressing rules
│   └── ingress-and-routing-plan.md # Ingress nodes & L3 PBR routing architecture/checklist
├── scripts/
│   ├── init.sh             # Server bootstrap script (run once as root)
│   └── awg-master.sh       # Master script installed to /usr/local/sbin/awg-master (v0.7.0)
└── src/
    ├── AwgTunnels.sln      # .NET 10 (LTS) solution
    ├── AwgTunnels.Core/    # Models, SQLite storage, JSON v2 import/export, allocators, X25519 keygen,
    │                       # SSH.NET pool, ingress & L3 PBR routing orchestrators
    ├── AwgTunnels.UI/      # Avalonia UI desktop client (servers, WG tunnels, WG/AWG ingress clients + QR codes,
    │                       # L3 PBR route chains, topology graph, iperf3 benchmarks)
    └── AwgTunnels.Tests/   # xUnit tests for parser, X25519, allocators, planner, layout, storage & orchestrators
```

## Features

- Dual-stack (`IPv4/30 + IPv6/126`) inter-server WireGuard tunnels with live status, ping, and transit mode.
- WireGuard and **AmneziaWG 2.0 / 3.1** ingress hubs (`wg-in-N`, `awg-in-N`) with local X25519 keygen, `.conf` export, QR codes, and per-device overrides (`Jc`, `Jmin`, `Jmax`, `I1`, `ContentPaddingAddition`).
- Declarative End-to-End L3 PBR routing chains (Option 2B: `ip rule` + `nftables` MSS clamping, isolation, IPv4/IPv6 NAT66 on Exit, `awg-routing.service` persistence).
- Interactive network topology graph (`TopologyCanvas`) with `IN`/`EXIT` badges and route chain highlighting.
- `iperf3` throughput benchmarks (TCP/UDP, IPv4/IPv6, `forward`/`reverse`/`both`/`bidir`, diagnostic presets).

## Build & Run Desktop Client (.NET 10 / Avalonia UI)

```powershell
dotnet restore src/AwgTunnels.sln
dotnet build src/AwgTunnels.sln
dotnet test src/AwgTunnels.sln
dotnet run --project src/AwgTunnels.UI/AwgTunnels.UI.csproj
```

Local SQLite database path on Windows:
`%LOCALAPPDATA%\AwgTunnels\awg-tunnels.db`

## Server initialization (Ubuntu 24.04 / 26.04)

Run `scripts/init.sh` as `root` on the target server. It creates a dedicated service user (`awg-agent` by default), configures SSH key access, installs `/usr/local/sbin/awg-master` with `root:root` ownership and `0700` permissions (executable only via `sudo`), and grants passwordless `sudo` strictly for that script. At the end, it optionally offers to install `wireguard-tools`, `nftables`, `iperf3`, and AmneziaWG (`amneziawg`, `amneziawg-tools` via `ppa:amnezia/ppa`); in non-interactive mode pass `--install-tools`, `--install-base-tools`, `--install-awg`, or `--skip-tools`.

### Interactive mode (paste a public key or auto-generate an `ed25519` keypair)

```bash
curl -fsSL https://raw.githubusercontent.com/RomikB/awg-tunnels/main/scripts/init.sh | sudo bash
```

### Non-interactive mode with an existing public key

```bash
curl -fsSL https://raw.githubusercontent.com/RomikB/awg-tunnels/main/scripts/init.sh \
  | sudo bash -s -- --pubkey "ssh-ed25519 AAAA..."
```

### Non-interactive mode with key generation and full utilities install

```bash
curl -fsSL https://raw.githubusercontent.com/RomikB/awg-tunnels/main/scripts/init.sh \
  | sudo bash -s -- --generate-key --install-tools
```

Available tool install flags: `--install-tools` (all), `--install-base-tools` (`wireguard-tools`, `nftables`, `iperf3`), `--install-awg` (`ppa:amnezia/ppa` → `amneziawg`, `amneziawg-tools`), `--skip-tools`.

### Local testing before pushing

```bash
sudo bash scripts/init.sh --local-master scripts/awg-master.sh --generate-key
```

### Verify from client

```bash
ssh awg-agent@<server-ip> "sudo /usr/local/sbin/awg-master info --json"
```
