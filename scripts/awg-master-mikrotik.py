#!/usr/bin/env python3
"""awg-master-mikrotik: privileged Linux relay agent managing a MikroTik RouterOS v7 router via REST API.

Uses only Python 3.12+ standard library (no venv, no pip dependencies).
Intended to be installed at /usr/local/sbin/awg-master-mikrotik (root:root, 0700).
"""

from __future__ import annotations

import base64
import configparser
import ipaddress
import json
import os
import py_compile
import re
import shutil
import signal
import socket
import stat
import subprocess
import sys
import tempfile
import time
import urllib.error
import urllib.parse
import urllib.request
import uuid
from typing import Any

SCRIPT_VERSION = "0.9.6"
SELF_PATH = "/usr/local/sbin/awg-master-mikrotik"
DEFAULT_REPO = "RomikB/awg-tunnels"
DEFAULT_REF = "main"
STATE_DIR = "/etc/awg-tunnels"
CONFIG_PATH = f"{STATE_DIR}/mikrotik.conf"
ROUTING_CONF = f"{STATE_DIR}/mikrotik-routing.conf"
TAG_PREFIX = "awg-tunnels:"
ROUTE_TAG_PREFIX = f"{TAG_PREFIX}route:"
BENCH_TAG_PREFIX = f"{TAG_PREFIX}bench:"
FW_INPUT_COMMENT = f"{TAG_PREFIX}fw:wg-in"
FW_MANGLE_BYPASS_SRC_COMMENT = f"{TAG_PREFIX}fw:mangle-bypass-src"
FW_MANGLE_BYPASS_DST_COMMENT = f"{TAG_PREFIX}fw:mangle-bypass-dst"
CLIENT_ADDR_LIST = "awg-tunnels-clients"
OUT_IFACE_LIST = "awg-tunnels-out"
RETURN_TABLE_NAME = "awg-return"
FWD_TABLE_PREFIX = "awg-fwd-"
FORWARD_TABLE_MIN = 200
FORWARD_TABLE_MAX = 299
FORWARD_PRIO_MIN = 10100
FORWARD_PRIO_MAX = 10999

IFACE_RE = re.compile(r"^[a-zA-Z0-9_-]{1,15}$")
PUBKEY_RE = re.compile(r"^[A-Za-z0-9+/]{42,44}={0,2}$")
REPO_RE = re.compile(r"^[A-Za-z0-9._-]+/[A-Za-z0-9._-]+$")
REF_RE = re.compile(r"^[A-Za-z0-9._/-]+$")
DURATION_RE = re.compile(r"(?:(\d+)w)?(?:(\d+)d)?(?:(\d+)h)?(?:(\d+)m)?(?:(\d+)s)?(?:(\d+)ms)?(?:(\d+)us)?")
HOST_RE = re.compile(r"^[A-Za-z0-9.-]+$")
LENGTH_RE = re.compile(r"^[0-9]+[KMGkmg]?$")
BITRATE_RE = re.compile(r"^[0-9]+(\.[0-9]+)?[KMGkmg]?$")


def json_fail(json_mode: bool, message: str, exit_code: int = 1) -> None:
    if json_mode:
        sys.stdout.write(json.dumps({"ok": False, "error": message}, ensure_ascii=False) + "\n")
    else:
        sys.stderr.write(f"Error: {message}\n")
    sys.exit(exit_code)


def json_ok(json_mode: bool, payload: dict[str, Any], text_lines: list[str] | None = None) -> None:
    if json_mode:
        out = {"ok": True}
        out.update(payload)
        sys.stdout.write(json.dumps(out, ensure_ascii=False) + "\n")
    else:
        for line in text_lines or []:
            sys.stdout.write(f"{line}\n")


def validate_iface(iface: str) -> bool:
    return bool(IFACE_RE.match(iface))


def validate_pubkey(key: str) -> bool:
    if not PUBKEY_RE.match(key):
        return False
    try:
        return len(base64.b64decode(key, validate=True)) == 32
    except Exception:
        return False


def validate_cidr(raw: str, family: int | None = None) -> bool:
    try:
        net = ipaddress.ip_network(raw, strict=False)
        if family is not None and net.version != family:
            return False
        return "/" in raw
    except ValueError:
        return False


def is_ipv6_cidr(raw: str) -> bool:
    return ":" in raw and "/" in raw


def parse_endpoint(raw: str) -> tuple[str, int] | None:
    if not raw or any(ch.isspace() for ch in raw):
        return None
    if raw.startswith("["):
        idx = raw.find("]:")
        if idx < 2:
            return None
        host = raw[1:idx]
        port_s = raw[idx + 2 :]
        try:
            addr = ipaddress.ip_address(host)
            if addr.version != 6:
                return None
        except ValueError:
            return None
    else:
        if raw.count(":") != 1:
            return None
        host, port_s = raw.split(":", 1)
        if not host:
            return None
        try:
            addr = ipaddress.ip_address(host)
            if addr.version != 4:
                return None
        except ValueError:
            if not HOST_RE.match(host):
                return None
    if not port_s.isdigit():
        return None
    port = int(port_s)
    if not (1 <= port <= 65535):
        return None
    return host, port


def format_endpoint(host: str, port: int | str) -> str:
    if ":" in host and not host.startswith("["):
        return f"[{host}]:{port}"
    return f"{host}:{port}"


def parse_ros_duration_seconds(raw: str | None) -> int:
    """Convert RouterOS duration like '1m23s' or '2d3h4m5s' to whole seconds."""
    if not raw or raw in ("none", "never"):
        return 0
    s = raw.strip()
    if s.isdigit():
        return int(s)
    m = DURATION_RE.fullmatch(s)
    if not m or not any(m.groups()):
        return 0
    weeks, days, hours, minutes, seconds, millis, micros = (int(g) if g else 0 for g in m.groups())
    total = weeks * 604800 + days * 86400 + hours * 3600 + minutes * 60 + seconds
    if total == 0 and (millis > 0 or micros > 0):
        return 1
    return total


def parse_ros_rtt_ms(raw: str | None) -> float | None:
    """Convert RouterOS ping time like '18ms420us' or '12ms' into milliseconds."""
    if not raw:
        return None
    s = raw.strip()
    m = DURATION_RE.fullmatch(s)
    if not m or not any(m.groups()):
        return None
    weeks, days, hours, minutes, seconds, millis, micros = (int(g) if g else 0 for g in m.groups())
    return (
        weeks * 604800_000.0
        + days * 86400_000.0
        + hours * 3600_000.0
        + minutes * 60_000.0
        + seconds * 1000.0
        + millis
        + micros / 1000.0
    )


def parse_peer_lines(raw: str) -> list[dict[str, Any]]:
    peers: list[dict[str, Any]] = []
    for line in raw.replace("\r", "").splitlines():
        line = line.strip()
        if not line or line.startswith("#"):
            continue
        parts = line.split()
        if len(parts) < 3:
            raise ValueError(f"invalid peer line (expected: <pubkey> <ipv4/32> <ipv6/128>): {line}")
        p_pub, p_v4, p_v6 = parts[0], parts[1], parts[2]
        if not validate_pubkey(p_pub):
            raise ValueError(f"invalid peer public key: '{p_pub}'")
        if not validate_cidr(p_v4, 4):
            raise ValueError(f"invalid peer IPv4 CIDR: '{p_v4}'")
        if not validate_cidr(p_v6, 6):
            raise ValueError(f"invalid peer IPv6 CIDR: '{p_v6}'")

        endpoint: tuple[str, int] | None = None
        keepalive = 0
        extra_allowed: list[str] = []
        psk: str | None = None

        for tok in parts[3:]:
            if tok.startswith("endpoint="):
                val = tok[len("endpoint=") :]
                ep = parse_endpoint(val)
                if ep is None:
                    raise ValueError(f"invalid peer endpoint: '{val}'")
                endpoint = ep
            elif tok.startswith("keepalive="):
                val = tok[len("keepalive=") :]
                if not val.isdigit():
                    raise ValueError(f"invalid peer keepalive: '{val}'")
                keepalive = int(val)
            elif tok.startswith("extra_allowed="):
                val = tok[len("extra_allowed=") :]
                for ec in val.split(","):
                    if not ec:
                        continue
                    if not validate_cidr(ec):
                        raise ValueError(f"invalid extra_allowed CIDR: '{ec}'")
                    extra_allowed.append(ec)
            elif tok.startswith("psk="):
                val = tok[len("psk=") :]
                if not validate_pubkey(val):
                    raise ValueError("invalid peer preshared key")
                psk = val
            else:
                raise ValueError(f"unknown peer option: '{tok}'")

        allowed = [p_v4, p_v6] + extra_allowed
        peers.append(
            {
                "public_key": p_pub,
                "allowed_ips": allowed,
                "endpoint": endpoint,
                "keepalive": keepalive,
                "psk": psk,
            }
        )
    return peers


def parse_routing_manifest(manifest: str) -> tuple[list[tuple[str, str]], list[tuple[str, str, int, int]], list[tuple[str, str]], bool]:
    returns: list[tuple[str, str]] = []
    forwards: list[tuple[str, str, int, int]] = []
    exits: list[tuple[str, str]] = []
    mss_on = True

    for line in manifest.replace("\r", "").splitlines():
        line = line.strip()
        if not line or line.startswith("#"):
            continue
        parts = line.split()
        kind = parts[0]
        if kind == "RETURN":
            if len(parts) != 3:
                raise ValueError(f"invalid RETURN directive: {line}")
            if not validate_cidr(parts[1]):
                raise ValueError(f"invalid RETURN CIDR: '{parts[1]}'")
            if not validate_iface(parts[2]):
                raise ValueError(f"invalid RETURN iface: '{parts[2]}'")
            returns.append((parts[1], parts[2]))
        elif kind == "FORWARD":
            if len(parts) != 5:
                raise ValueError(f"invalid FORWARD directive: {line}")
            if not validate_cidr(parts[1]):
                raise ValueError(f"invalid FORWARD CIDR: '{parts[1]}'")
            if not validate_iface(parts[2]):
                raise ValueError(f"invalid FORWARD iface: '{parts[2]}'")
            if not parts[3].isdigit() or not (FORWARD_TABLE_MIN <= int(parts[3]) <= FORWARD_TABLE_MAX):
                raise ValueError(f"invalid FORWARD table_id (expected {FORWARD_TABLE_MIN}-{FORWARD_TABLE_MAX}): '{parts[3]}'")
            if not parts[4].isdigit() or not (FORWARD_PRIO_MIN <= int(parts[4]) <= FORWARD_PRIO_MAX):
                raise ValueError(f"invalid FORWARD prio (expected {FORWARD_PRIO_MIN}-{FORWARD_PRIO_MAX}): '{parts[4]}'")
            forwards.append((parts[1], parts[2], int(parts[3]), int(parts[4])))
        elif kind == "EXIT":
            if len(parts) != 3:
                raise ValueError(f"invalid EXIT directive: {line}")
            if not validate_cidr(parts[1]):
                raise ValueError(f"invalid EXIT CIDR: '{parts[1]}'")
            if parts[2] != "auto" and not validate_iface(parts[2]):
                raise ValueError(f"invalid EXIT wan iface: '{parts[2]}'")
            exits.append((parts[1], parts[2]))
        elif kind == "MSS":
            if len(parts) != 2 or parts[1] not in ("on", "off"):
                raise ValueError(f"invalid MSS directive: {line}")
            mss_on = parts[1] == "on"
        else:
            raise ValueError(f"unknown routing directive: '{kind}'")

    return returns, forwards, exits, mss_on


class RouterOsError(RuntimeError):
    pass


class RouterOsConfig:
    def __init__(self, path: str = CONFIG_PATH) -> None:
        if not os.path.isfile(path):
            raise RouterOsError(f"MikroTik config not found: {path}. Run init-mikrotik.sh first.")
        cp = configparser.ConfigParser()
        cp.read(path, encoding="utf-8")
        if not cp.has_section("mikrotik"):
            raise RouterOsError(f"Missing [mikrotik] section in {path}")
        sec = cp["mikrotik"]
        self.host = sec.get("host", "").strip()
        self.port = sec.getint("port", fallback=80)
        self.scheme = sec.get("scheme", "http").strip().lower()
        self.user = sec.get("user", "").strip()
        self.password = sec.get("password", "")
        self.wan_v4 = sec.get("wan_v4", "").strip() or None
        self.wan_v6 = sec.get("wan_v6", "").strip() or None
        self.timeout = sec.getint("timeout", fallback=15)

        if not self.host or not self.user:
            raise RouterOsError(f"Invalid MikroTik config in {path}: host and user are required")
        if self.scheme not in ("http", "https"):
            raise RouterOsError(f"Invalid scheme '{self.scheme}' in {path}")


class RouterOsClient:
    def __init__(self, cfg: RouterOsConfig) -> None:
        self.cfg = cfg
        host_fmt = f"[{cfg.host}]" if ":" in cfg.host and not cfg.host.startswith("[") else cfg.host
        self.base_url = f"{cfg.scheme}://{host_fmt}:{cfg.port}/rest"
        token = base64.b64encode(f"{cfg.user}:{cfg.password}".encode("utf-8")).decode("ascii")
        self.auth_header = f"Basic {token}"

    def _request(self, method: str, path: str, body: dict[str, Any] | None = None, query: dict[str, str] | None = None) -> Any:
        url = f"{self.base_url}/{path.lstrip('/')}"
        if query:
            url += "?" + urllib.parse.urlencode(query)
        data = None
        headers = {
            "Authorization": self.auth_header,
            "Accept": "application/json",
        }
        if body is not None:
            data = json.dumps(body).encode("utf-8")
            headers["Content-Type"] = "application/json"

        req = urllib.request.Request(url, data=data, headers=headers, method=method)
        try:
            with urllib.request.urlopen(req, timeout=self.cfg.timeout) as resp:
                raw = resp.read().decode("utf-8", errors="replace").strip()
                if not raw:
                    return None
                return json.loads(raw)
        except urllib.error.HTTPError as exc:
            err_body = exc.read().decode("utf-8", errors="replace").strip()
            msg = err_body
            try:
                parsed = json.loads(err_body)
                if isinstance(parsed, dict):
                    msg = parsed.get("detail") or parsed.get("message") or err_body
            except Exception:
                pass
            raise RouterOsError(f"RouterOS REST {method} {path} failed ({exc.code}): {msg}") from exc
        except urllib.error.URLError as exc:
            raise RouterOsError(f"Cannot reach MikroTik REST API ({self.base_url}): {exc.reason}") from exc

    def get(self, path: str, query: dict[str, str] | None = None) -> Any:
        return self._request("GET", path, query=query)

    def put(self, path: str, body: dict[str, Any]) -> Any:
        return self._request("PUT", path, body=body)

    def patch(self, path: str, body: dict[str, Any]) -> Any:
        return self._request("PATCH", path, body=body)

    def post(self, path: str, body: dict[str, Any]) -> Any:
        return self._request("POST", path, body=body)

    def delete(self, path: str) -> Any:
        return self._request("DELETE", path)


def is_managed_comment(comment: str | None) -> bool:
    return isinstance(comment, str) and comment.startswith(TAG_PREFIX)


def is_managed_route_comment(comment: str | None) -> bool:
    return isinstance(comment, str) and comment.startswith(ROUTE_TAG_PREFIX)


def is_bench_comment(comment: str | None) -> bool:
    return isinstance(comment, str) and comment.startswith(BENCH_TAG_PREFIX)


def iface_comment(iface: str, no_firewall: bool = False) -> str:
    base = f"{TAG_PREFIX}iface:{iface}"
    return f"{base}:nofw" if no_firewall else base


def is_nofw_iface_comment(comment: str | None) -> bool:
    return (
        isinstance(comment, str)
        and comment.startswith(f"{TAG_PREFIX}iface:")
        and comment.endswith(":nofw")
    )


def parse_port_list(raw: str | None) -> list[int]:
    if not raw:
        return []
    ports: set[int] = set()
    for part in str(raw).split(","):
        tok = part.strip()
        if tok.isdigit():
            val = int(tok)
            if 1 <= val <= 65535:
                ports.add(val)
    return sorted(ports)


def find_last_chain_drop_id(rules: list[dict[str, Any]], chain: str) -> str | None:
    anchor_id: str | None = None
    for rule in rules:
        if rule.get("chain") != chain:
            continue
        if rule.get("action") not in ("drop", "reject"):
            continue
        if rule.get("disabled") in ("true", True):
            continue
        if rule.get("dynamic") in ("true", True):
            continue
        rid = rule.get(".id")
        if isinstance(rid, str) and rid:
            anchor_id = rid
    return anchor_id


def find_last_input_drop_id(rules: list[dict[str, Any]]) -> str | None:
    return find_last_chain_drop_id(rules, "input")


def ensure_mangle_prerouting_bypass(
    client: RouterOsClient,
    mangle_path: str,
    fam_label: str,
    warnings: list[str],
) -> None:
    try:
        rules = client.get(mangle_path) or []
    except RouterOsError as exc:
        warnings.append(f"{fam_label} mangle prerouting check skipped: {exc}")
        return

    has_mark_routing = any(
        r.get("chain") == "prerouting"
        and r.get("action") == "mark-routing"
        and r.get("disabled") not in ("true", True)
        and r.get("dynamic") not in ("true", True)
        for r in rules
    )
    if not has_mark_routing:
        return

    existing_comments = {r.get("comment") for r in rules}
    first_id = next(
        (
            r.get(".id")
            for r in rules
            if r.get("chain") == "prerouting"
            and r.get("dynamic") not in ("true", True)
            and isinstance(r.get(".id"), str)
            and r.get(".id")
        ),
        None,
    )

    for comment, match_key in (
        (FW_MANGLE_BYPASS_SRC_COMMENT, "src-address-list"),
        (FW_MANGLE_BYPASS_DST_COMMENT, "dst-address-list"),
    ):
        # Never modify or move existing bypass rules so the user can tune/reorder them freely.
        if comment in existing_comments:
            continue
        payload: dict[str, Any] = {
            "chain": "prerouting",
            match_key: CLIENT_ADDR_LIST,
            "action": "accept",
            "comment": comment,
        }
        if first_id:
            payload["place-before"] = first_id
        try:
            client.post(f"{mangle_path}/add", payload)
        except RouterOsError as exc:
            warnings.append(f"{fam_label} mangle prerouting bypass rule '{comment}' skipped: {exc}")


def get_managed_iface_listen_port(client: RouterOsClient, iface: str, skip_nofw: bool = False) -> int | None:
    existing = client.get("interface/wireguard", {"name": iface}) or []
    for obj in existing:
        comment = obj.get("comment")
        if is_managed_comment(comment):
            if skip_nofw and is_nofw_iface_comment(comment):
                return None
            raw_port = str(obj.get("listen-port") or "").strip()
            if raw_port.isdigit() and int(raw_port) > 0:
                return int(raw_port)
    return None


def is_port_used_by_other_managed_iface(client: RouterOsClient, exclude_iface: str, port: int) -> bool:
    for obj in client.get("interface/wireguard") or []:
        comment = obj.get("comment")
        if not is_managed_comment(comment) or is_nofw_iface_comment(comment):
            continue
        if (obj.get("name") or "") == exclude_iface:
            continue
        if obj.get("disabled") in ("true", True):
            continue
        raw_port = str(obj.get("listen-port") or "").strip()
        if raw_port.isdigit() and int(raw_port) == port:
            return True
    return False


def sync_input_firewall_ports(
    client: RouterOsClient,
    add_ports: list[int],
    remove_ports: list[int],
) -> None:
    clean_add = {p for p in add_ports if 1 <= p <= 65535}
    clean_remove = {p for p in remove_ports if 1 <= p <= 65535}
    if not clean_add and not clean_remove:
        return

    for fam_path in ("ip/firewall/filter", "ipv6/firewall/filter"):
        try:
            rules = client.get(fam_path) or []
            existing = next((r for r in rules if r.get("comment") == FW_INPUT_COMMENT), None)

            if existing is not None:
                cur_ports = set(parse_port_list(existing.get("dst-port")))
                new_ports = sorted((cur_ports - clean_remove) | clean_add)
                is_disabled = existing.get("disabled") in ("true", True)

                if new_ports:
                    new_dst = ",".join(str(p) for p in new_ports)
                    cur_dst_norm = ",".join(str(p) for p in parse_port_list(existing.get("dst-port")))
                    if new_dst != cur_dst_norm or is_disabled:
                        client.patch(
                            f"{fam_path}/{existing['.id']}",
                            {"dst-port": new_dst, "disabled": "false"},
                        )
                else:
                    if not is_disabled or (existing.get("dst-port") or "").strip() != "":
                        client.patch(
                            f"{fam_path}/{existing['.id']}",
                            {"dst-port": "", "disabled": "true"},
                        )
            elif clean_add:
                payload: dict[str, Any] = {
                    "chain": "input",
                    "action": "accept",
                    "protocol": "udp",
                    "dst-port": ",".join(str(p) for p in sorted(clean_add)),
                    "comment": FW_INPUT_COMMENT,
                    "disabled": "false",
                }
                anchor_id = find_last_input_drop_id(rules)
                if anchor_id:
                    payload["place-before"] = anchor_id
                client.post(f"{fam_path}/add", payload)
        except RouterOsError:
            # e.g. IPv6 firewall disabled/unavailable on router — do not fail WG interface setup
            continue


def detect_default_wan(client: RouterOsClient, ipv6: bool) -> str | None:
    path = "ipv6/route" if ipv6 else "ip/route"
    dst = "::/0" if ipv6 else "0.0.0.0/0"
    routes = client.get(path) or []
    for r in routes:
        if r.get("dst-address") != dst:
            continue
        if r.get("active") not in ("true", True):
            continue
        table = r.get("routing-table") or "main"
        if table != "main":
            continue
        gw = r.get("immediate-gw") or r.get("gateway") or ""
        if "%" in gw:
            return gw.split("%", 1)[1].split(",")[0].strip() or None
        if isinstance(gw, str) and gw and not any(ch in gw for ch in (".", ":")):
            return gw.strip()
    return None


def get_primary_wg_pubkey(client: RouterOsClient) -> str | None:
    ifaces = client.get("interface/wireguard") or []
    for iface in ifaces:
        if not is_managed_comment(iface.get("comment")):
            continue
        pub = (iface.get("public-key") or "").strip()
        if pub:
            return pub
    return None


def ensure_wg_interface(
    client: RouterOsClient,
    iface: str,
    listen_port: int | None,
    no_firewall: bool = False,
) -> tuple[dict[str, Any], bool]:
    existing = client.get("interface/wireguard", {"name": iface}) or []
    payload: dict[str, Any] = {
        "name": iface,
        "comment": iface_comment(iface, no_firewall),
        "disabled": "false",
    }
    if listen_port and listen_port > 0:
        payload["listen-port"] = str(listen_port)

    if existing:
        obj = existing[0]
        obj_id = obj[".id"]
        if not is_managed_comment(obj.get("comment")):
            raise RouterOsError(f"WireGuard interface '{iface}' exists and is not managed by awg-tunnels")
        updated = client.patch(f"interface/wireguard/{obj_id}", payload)
        return updated or obj, False

    created = client.put("interface/wireguard", payload)
    return created, True


def sync_interface_addresses(client: RouterOsClient, iface: str, ipv4_cidr: str, ipv6_cidr: str) -> None:
    for fam_path, target_cidr in (("ip/address", ipv4_cidr), ("ipv6/address", ipv6_cidr)):
        existing = client.get(fam_path, {"interface": iface}) or []
        desired = target_cidr.strip()
        found = False
        for addr in existing:
            if not is_managed_comment(addr.get("comment")):
                continue
            if (addr.get("address") or "").strip().lower() == desired.lower() and not found:
                found = True
                if addr.get("disabled") in ("true", True):
                    client.patch(f"{fam_path}/{addr['.id']}", {"disabled": "false"})
            else:
                client.delete(f"{fam_path}/{addr['.id']}")
        if not found:
            payload: dict[str, Any] = {
                "address": desired,
                "interface": iface,
                "comment": f"{TAG_PREFIX}addr:{iface}",
            }
            if fam_path == "ipv6/address":
                payload["advertise"] = "false"
            client.put(fam_path, payload)


def build_peer_payload(iface: str, peer: dict[str, Any]) -> dict[str, Any]:
    payload: dict[str, Any] = {
        "interface": iface,
        "public-key": peer["public_key"],
        "allowed-address": ",".join(peer["allowed_ips"]),
        "comment": f"{TAG_PREFIX}peer:{iface}",
        "disabled": "false",
    }
    ep = peer.get("endpoint")
    if ep is not None:
        payload["endpoint-address"] = ep[0]
        payload["endpoint-port"] = str(ep[1])
        payload["responder"] = "false"
    else:
        payload["endpoint-address"] = ""
        payload["endpoint-port"] = "0"
        payload["responder"] = "true"
    ka = peer.get("keepalive") or 0
    payload["persistent-keepalive"] = f"{ka}s" if ka > 0 else "0s"
    if peer.get("psk"):
        payload["preshared-key"] = peer["psk"]
    return payload


def cmd_status(json_mode: bool) -> None:
    cfg = RouterOsConfig()
    client = RouterOsClient(cfg)
    identity = client.get("system/identity") or {}
    resource = client.get("system/resource") or {}
    name = identity.get("name", "unknown")
    ver = resource.get("version", "unknown")
    if json_mode:
        json_ok(json_mode, {"version": SCRIPT_VERSION, "platform": "mikrotik", "hostname": name, "routeros_version": ver})
    else:
        print(f"version={SCRIPT_VERSION}")
        print("platform=mikrotik")
        print(f"hostname={name}")
        print(f"routeros_version={ver}")


def cmd_info(args: list[str]) -> None:
    json_mode = "--json" in args
    for a in args:
        if a != "--json":
            json_fail(json_mode, f"unknown option: {a}")
    cfg = RouterOsConfig()
    client = RouterOsClient(cfg)
    identity = client.get("system/identity") or {}
    resource = client.get("system/resource") or {}
    ros_ver = resource.get("version", "unknown")
    arch = resource.get("architecture-name") or resource.get("board-name") or "routeros"
    pubkey = get_primary_wg_pubkey(client)
    wan_v4 = cfg.wan_v4 or detect_default_wan(client, ipv6=False)
    wan_v6 = cfg.wan_v6 or detect_default_wan(client, ipv6=True)

    payload = {
        "version": SCRIPT_VERSION,
        "platform": "mikrotik",
        "hostname": identity.get("name", "mikrotik"),
        "os": f"RouterOS {ros_ver}",
        "kernel": arch,
        "tools": {
            "wg": True,
            "wg_quick": True,
            "awg": False,
            "awg_quick": False,
            "iperf3": shutil.which("iperf3") is not None,
            "nft": True,
            "ip": True,
        },
        "wg_public_key": pubkey,
        "awg_public_key": None,
        "awg_version": None,
        "default_wan_v4": wan_v4,
        "default_wan_v6": wan_v6,
    }
    json_ok(json_mode, payload, [f"{k}={v}" for k, v in payload.items()])


def cmd_self_update(args: list[str]) -> None:
    repo = DEFAULT_REPO
    ref = DEFAULT_REF
    json_mode = False
    i = 0
    while i < len(args):
        if args[i] == "--repo" and i + 1 < len(args):
            repo = args[i + 1]
            i += 2
        elif args[i] == "--ref" and i + 1 < len(args):
            ref = args[i + 1]
            i += 2
        elif args[i] == "--json":
            json_mode = True
            i += 1
        else:
            json_fail(json_mode, f"unknown option: {args[i]}")

    if not REPO_RE.match(repo):
        json_fail(json_mode, f"invalid repository format: {repo}")
    if not REF_RE.match(ref) or ".." in ref:
        json_fail(json_mode, f"invalid git ref: {ref}")

    url = f"https://raw.githubusercontent.com/{repo}/{ref}/scripts/awg-master-mikrotik.py"
    with tempfile.TemporaryDirectory() as td:
        staged = os.path.join(td, "awg-master-mikrotik.py")
        try:
            with urllib.request.urlopen(url, timeout=20) as resp:
                raw = resp.read().replace(b"\r", b"")
        except Exception as exc:
            json_fail(json_mode, f"failed to download {url}: {exc}")
            return
        if not raw.startswith(b"#!"):
            json_fail(json_mode, "downloaded script does not start with a shebang (#!)")
        with open(staged, "wb") as fh:
            fh.write(raw)
        try:
            py_compile.compile(staged, doraise=True)
        except py_compile.PyCompileError as exc:
            json_fail(json_mode, f"downloaded script failed syntax check: {exc}")
        m = re.search(rb'^SCRIPT_VERSION\s*=\s*"([^"]+)"', raw, re.MULTILINE)
        new_ver = m.group(1).decode("ascii") if m else "unknown"
        shutil.copyfile(staged, SELF_PATH)
        os.chown(SELF_PATH, 0, 0)
        os.chmod(SELF_PATH, 0o700)

    json_ok(json_mode, {"previous_version": SCRIPT_VERSION, "new_version": new_ver}, [f"updated {SCRIPT_VERSION} -> {new_ver}"])


def cmd_wg_key_ensure(args: list[str]) -> None:
    json_mode = "--json" in args
    cfg = RouterOsConfig()
    client = RouterOsClient(cfg)
    pub = get_primary_wg_pubkey(client)
    created = False
    if not pub:
        # RouterOS keys live on each WG interface; create a disabled placeholder if none exists.
        iface = ensure_wg_interface(client, "wg-awg-key", None)[0]
        pub = (iface.get("public-key") or "").strip()
        created = True
        if iface.get(".id"):
            client.patch(f"interface/wireguard/{iface['.id']}", {"disabled": "true"})
    json_ok(json_mode, {"created": created, "public_key": pub}, [f"created={created}", f"public_key={pub}"])


def parse_opts(args: list[str]) -> tuple[dict[str, str], set[str]]:
    opts: dict[str, str] = {}
    flags: set[str] = set()
    i = 0
    while i < len(args):
        tok = args[i]
        if tok in ("--json", "--transit", "--force", "--peers-stdin", "--no-firewall"):
            flags.add(tok)
            i += 1
        elif tok.startswith("--") and i + 1 < len(args):
            opts[tok] = args[i + 1]
            i += 2
        else:
            raise ValueError(f"unknown or incomplete option: {tok}")
    return opts, flags


def cmd_wg_create(args: list[str]) -> None:
    json_mode = "--json" in args
    try:
        opts, flags = parse_opts(args)
    except ValueError as exc:
        json_fail(json_mode, str(exc))
        return

    iface = opts.get("--iface", "")
    ipv4 = opts.get("--ipv4", "")
    ipv6 = opts.get("--ipv6", "")
    peer_pubkey = opts.get("--peer-pubkey", "")
    peer_ipv4 = opts.get("--peer-ipv4", "")
    peer_ipv6 = opts.get("--peer-ipv6", "")
    listen_port_s = opts.get("--listen-port", "")
    endpoint_s = opts.get("--endpoint", "")
    keepalive_s = opts.get("--keepalive", "25")
    transit = "--transit" in flags
    force = "--force" in flags

    if not validate_iface(iface):
        json_fail(json_mode, f"invalid interface name: '{iface}'")
    if not validate_cidr(ipv4, 4) or not validate_cidr(ipv6, 6):
        json_fail(json_mode, "valid --ipv4 and --ipv6 CIDRs are required")
    if peer_pubkey:
        if not validate_pubkey(peer_pubkey):
            json_fail(json_mode, "invalid --peer-pubkey")
        if not transit and (not validate_cidr(peer_ipv4, 4) or not validate_cidr(peer_ipv6, 6)):
            json_fail(json_mode, "--peer-ipv4 and --peer-ipv6 are required unless --transit is set")

    listen_port: int | None = None
    if listen_port_s:
        if not listen_port_s.isdigit() or not (1 <= int(listen_port_s) <= 65535):
            json_fail(json_mode, f"invalid listen port: '{listen_port_s}'")
        listen_port = int(listen_port_s)

    endpoint = parse_endpoint(endpoint_s) if endpoint_s else None
    if endpoint_s and endpoint is None:
        json_fail(json_mode, f"invalid endpoint: '{endpoint_s}'")

    keepalive = int(keepalive_s) if keepalive_s.isdigit() else 25

    cfg = RouterOsConfig()
    client = RouterOsClient(cfg)

    existing = client.get("interface/wireguard", {"name": iface}) or []
    if existing and not force:
        json_fail(json_mode, f"interface already exists: {iface}")

    old_port = get_managed_iface_listen_port(client, iface) if existing else None
    wg_obj, _ = ensure_wg_interface(client, iface, listen_port)
    sync_interface_addresses(client, iface, ipv4, ipv6)

    add_ports = [listen_port] if (listen_port is not None and listen_port > 0) else []
    remove_ports = (
        [old_port]
        if old_port and old_port not in add_ports and not is_port_used_by_other_managed_iface(client, iface, old_port)
        else []
    )
    sync_input_firewall_ports(client, add_ports, remove_ports)

    # Replace managed peers on this interface for 1:1 tunnel
    for p in client.get("interface/wireguard/peers", {"interface": iface}) or []:
        if is_managed_comment(p.get("comment")):
            client.delete(f"interface/wireguard/peers/{p['.id']}")

    if peer_pubkey:
        allowed = ["0.0.0.0/0", "::/0"] if transit else [peer_ipv4, peer_ipv6]
        peer_payload = build_peer_payload(
            iface,
            {
                "public_key": peer_pubkey,
                "allowed_ips": allowed,
                "endpoint": endpoint,
                "keepalive": keepalive,
                "psk": None,
            },
        )
        client.put("interface/wireguard/peers", peer_payload)

    actual_port = int(wg_obj.get("listen-port") or listen_port or 0)
    pub = (wg_obj.get("public-key") or "").strip()
    json_ok(
        json_mode,
        {"iface": iface, "listen_port": actual_port, "public_key": pub, "transit": transit},
        [f"created={iface}", f"listen_port={actual_port}", f"public_key={pub}", f"transit={str(transit).lower()}"],
    )


def cmd_wg_set_peer(args: list[str]) -> None:
    json_mode = "--json" in args
    try:
        opts, flags = parse_opts(args)
    except ValueError as exc:
        json_fail(json_mode, str(exc))
        return

    iface = opts.get("--iface", "")
    peer_pubkey = opts.get("--peer-pubkey", "")
    peer_ipv4 = opts.get("--peer-ipv4", "")
    peer_ipv6 = opts.get("--peer-ipv6", "")
    endpoint_s = opts.get("--endpoint", "")
    keepalive_s = opts.get("--keepalive", "0")
    transit = "--transit" in flags

    if not validate_iface(iface):
        json_fail(json_mode, f"invalid interface name: '{iface}'")
    if not validate_pubkey(peer_pubkey):
        json_fail(json_mode, "invalid or missing --peer-pubkey")
    if not transit and (not validate_cidr(peer_ipv4, 4) or not validate_cidr(peer_ipv6, 6)):
        json_fail(json_mode, "valid --peer-ipv4 and --peer-ipv6 are required unless --transit is set")

    endpoint = parse_endpoint(endpoint_s) if endpoint_s else None
    if endpoint_s and endpoint is None:
        json_fail(json_mode, f"invalid endpoint: '{endpoint_s}'")
    if keepalive_s and not keepalive_s.isdigit():
        json_fail(json_mode, f"invalid keepalive: '{keepalive_s}'")
    keepalive = int(keepalive_s) if keepalive_s else 0

    cfg = RouterOsConfig()
    client = RouterOsClient(cfg)

    existing_ifaces = [
        i for i in (client.get("interface/wireguard", {"name": iface}) or [])
        if is_managed_comment(i.get("comment"))
    ]
    if not existing_ifaces:
        json_fail(json_mode, f"managed WireGuard interface not found: '{iface}'")

    for p in client.get("interface/wireguard/peers", {"interface": iface}) or []:
        if is_managed_comment(p.get("comment")):
            client.delete(f"interface/wireguard/peers/{p['.id']}")

    allowed = ["0.0.0.0/0", "::/0"] if transit else [peer_ipv4, peer_ipv6]
    peer_payload = build_peer_payload(
        iface,
        {
            "public_key": peer_pubkey,
            "allowed_ips": allowed,
            "endpoint": endpoint,
            "keepalive": keepalive,
            "psk": None,
        },
    )
    client.put("interface/wireguard/peers", peer_payload)

    json_ok(
        json_mode,
        {"iface": iface, "peer_public_key": peer_pubkey, "reloaded_live": True},
        [f"iface={iface}", f"peer_public_key={peer_pubkey}", "reloaded_live=true"],
    )


def cmd_wg_set_transit(args: list[str]) -> None:
    json_mode = "--json" in args
    try:
        opts, _ = parse_opts(args)
    except ValueError as exc:
        json_fail(json_mode, str(exc))
        return

    iface = opts.get("--iface", "")
    enabled_s = opts.get("--enabled", "")
    peer_ipv4 = opts.get("--peer-ipv4", "")
    peer_ipv6 = opts.get("--peer-ipv6", "")

    if not validate_iface(iface):
        json_fail(json_mode, f"invalid interface name: '{iface}'")
    if enabled_s not in ("true", "false"):
        json_fail(json_mode, "--enabled must be true or false")
    enabled = enabled_s == "true"
    if not enabled and (not validate_cidr(peer_ipv4, 4) or not validate_cidr(peer_ipv6, 6)):
        json_fail(json_mode, "valid --peer-ipv4 and --peer-ipv6 are required when disabling transit mode")

    target_allowed = "0.0.0.0/0,::/0" if enabled else f"{peer_ipv4},{peer_ipv6}"
    cfg = RouterOsConfig()
    client = RouterOsClient(cfg)
    peers = [p for p in (client.get("interface/wireguard/peers", {"interface": iface}) or []) if is_managed_comment(p.get("comment"))]
    if not peers:
        json_fail(json_mode, f"no managed peer found on interface '{iface}'")

    changed = False
    for p in peers:
        cur = (p.get("allowed-address") or "").replace(" ", "")
        if cur != target_allowed:
            client.patch(f"interface/wireguard/peers/{p['.id']}", {"allowed-address": target_allowed})
            changed = True

    json_ok(json_mode, {"iface": iface, "transit": enabled, "changed": changed}, [f"iface={iface}", f"transit={enabled_s}", f"changed={str(changed).lower()}"])


def cmd_wg_ingress_sync(args: list[str]) -> None:
    json_mode = "--json" in args
    try:
        opts, flags = parse_opts(args)
    except ValueError as exc:
        json_fail(json_mode, str(exc))
        return

    iface = opts.get("--iface", "")
    ipv4 = opts.get("--ipv4", "")
    ipv6 = opts.get("--ipv6", "")
    listen_port_s = opts.get("--listen-port", "0")
    peers_b64 = opts.get("--peers-b64", "")
    no_firewall = "--no-firewall" in flags

    if not validate_iface(iface):
        json_fail(json_mode, f"invalid interface name: '{iface}'")
    if not validate_cidr(ipv4, 4) or not validate_cidr(ipv6, 6):
        json_fail(json_mode, "invalid --ipv4 or --ipv6 CIDR")
    if not listen_port_s.isdigit() or not (0 <= int(listen_port_s) <= 65535):
        json_fail(json_mode, f"invalid --listen-port: '{listen_port_s}'")
    listen_port = int(listen_port_s)

    peers_raw = ""
    if peers_b64:
        try:
            peers_raw = base64.b64decode(peers_b64).decode("utf-8")
        except Exception:
            json_fail(json_mode, "invalid base64 in --peers-b64")
    elif "--peers-stdin" in flags:
        peers_raw = sys.stdin.read()

    try:
        desired_peers = parse_peer_lines(peers_raw)
    except ValueError as exc:
        json_fail(json_mode, str(exc))
        return

    cfg = RouterOsConfig()
    client = RouterOsClient(cfg)

    old_port = get_managed_iface_listen_port(client, iface, skip_nofw=True)
    wg_obj, created = ensure_wg_interface(
        client,
        iface,
        listen_port if listen_port > 0 else None,
        no_firewall=no_firewall,
    )
    sync_interface_addresses(client, iface, ipv4, ipv6)

    add_ports = [listen_port] if (listen_port > 0 and not no_firewall) else []
    remove_ports = (
        [old_port]
        if old_port and old_port not in add_ports and not is_port_used_by_other_managed_iface(client, iface, old_port)
        else []
    )
    sync_input_firewall_ports(client, add_ports, remove_ports)

    existing_peers = [
        p for p in (client.get("interface/wireguard/peers", {"interface": iface}) or [])
        if is_managed_comment(p.get("comment"))
    ]
    by_pub = {(p.get("public-key") or "").strip(): p for p in existing_peers}
    desired_pubs = {p["public_key"] for p in desired_peers}

    for pub, old in by_pub.items():
        if pub not in desired_pubs:
            client.delete(f"interface/wireguard/peers/{old['.id']}")

    for peer in desired_peers:
        payload = build_peer_payload(iface, peer)
        if peer["public_key"] in by_pub:
            client.patch(f"interface/wireguard/peers/{by_pub[peer['public_key']]['.id']}", payload)
        else:
            client.put("interface/wireguard/peers", payload)

    actual_port = int(wg_obj.get("listen-port") or listen_port or 0)
    pub_key = (wg_obj.get("public-key") or "").strip()
    json_ok(
        json_mode,
        {
            "iface": iface,
            "listen_port": actual_port,
            "public_key": pub_key,
            "peer_count": len(desired_peers),
            "reloaded_live": not created,
        },
        [f"iface={iface}", f"listen_port={actual_port}", f"peer_count={len(desired_peers)}"],
    )


def cmd_wg_delete(args: list[str]) -> None:
    json_mode = "--json" in args
    try:
        opts, _ = parse_opts(args)
    except ValueError as exc:
        json_fail(json_mode, str(exc))
        return

    iface = opts.get("--iface", "")
    if not validate_iface(iface):
        json_fail(json_mode, f"invalid interface name: '{iface}'")

    cfg = RouterOsConfig()
    client = RouterOsClient(cfg)

    old_port = get_managed_iface_listen_port(client, iface, skip_nofw=True)

    for p in client.get("interface/wireguard/peers", {"interface": iface}) or []:
        if is_managed_comment(p.get("comment")):
            client.delete(f"interface/wireguard/peers/{p['.id']}")
    for fam_path in ("ip/address", "ipv6/address"):
        for addr in client.get(fam_path, {"interface": iface}) or []:
            if is_managed_comment(addr.get("comment")):
                client.delete(f"{fam_path}/{addr['.id']}")
    for obj in client.get("interface/wireguard", {"name": iface}) or []:
        if is_managed_comment(obj.get("comment")):
            client.delete(f"interface/wireguard/{obj['.id']}")

    if old_port and not is_port_used_by_other_managed_iface(client, iface, old_port):
        sync_input_firewall_ports(client, [], [old_port])

    json_ok(json_mode, {"iface": iface, "deleted": True}, [f"deleted={iface}"])


def cmd_wg_status(args: list[str]) -> None:
    json_mode = "--json" in args
    cfg = RouterOsConfig()
    client = RouterOsClient(cfg)
    ifaces = client.get("interface/wireguard") or []
    peers = client.get("interface/wireguard/peers") or []

    now = int(time.time())
    peers_by_iface: dict[str, list[dict[str, Any]]] = {}
    for p in peers:
        iname = p.get("interface") or ""
        hs_age = parse_ros_duration_seconds(p.get("last-handshake"))
        hs_unix = (now - hs_age) if hs_age > 0 else 0
        ep_host = (p.get("current-endpoint-address") or p.get("endpoint-address") or "").strip()
        ep_port = (p.get("current-endpoint-port") or p.get("endpoint-port") or "").strip()
        ep_str = format_endpoint(ep_host, ep_port) if ep_host and ep_port not in ("", "0") else None
        rx = int(p.get("rx") or 0)
        tx = int(p.get("tx") or 0)
        ka = parse_ros_duration_seconds(p.get("persistent-keepalive"))
        peers_by_iface.setdefault(iname, []).append(
            {
                "public_key": (p.get("public-key") or "").strip(),
                "endpoint": ep_str,
                "allowed_ips": (p.get("allowed-address") or "").replace(",", ", "),
                "latest_handshake_unix": hs_unix,
                "rx_bytes": rx,
                "tx_bytes": tx,
                "keepalive": ka,
            }
        )

    out_ifaces = []
    for iface in ifaces:
        if iface.get("disabled") in ("true", True):
            continue
        iname = iface.get("name") or ""
        lport = int(iface.get("listen-port") or 0)
        out_ifaces.append(
            {
                "iface": iname,
                "public_key": (iface.get("public-key") or "").strip(),
                "listen_port": lport,
                "peers": peers_by_iface.get(iname, []),
            }
        )

    json_ok(json_mode, {"wg_installed": True, "interfaces": out_ifaces})


def ensure_routing_table(client: RouterOsClient, name: str, existing_names: set[str]) -> None:
    if name in existing_names:
        return
    client.put("routing/table", {"name": name, "fib": "", "comment": f"{TAG_PREFIX}route:table"})
    existing_names.add(name)


def ensure_interface_list(client: RouterOsClient, name: str) -> None:
    existing = client.get("interface/list", {"name": name}) or []
    if existing:
        return
    client.put("interface/list", {"name": name, "comment": f"{TAG_PREFIX}route:list"})


def clear_managed_routing(client: RouterOsClient) -> None:
    for path in (
        "routing/rule",
        "ip/route",
        "ipv6/route",
        "ip/firewall/mangle",
        "ipv6/firewall/mangle",
        "ip/firewall/filter",
        "ipv6/firewall/filter",
        "ip/firewall/nat",
        "ipv6/firewall/nat",
        "ip/firewall/address-list",
        "ipv6/firewall/address-list",
        "interface/list/member",
        "interface/list",
    ):
        try:
            items = client.get(path) or []
        except RouterOsError:
            continue
        for item in items:
            if is_managed_route_comment(item.get("comment")):
                try:
                    client.delete(f"{path}/{item['.id']}")
                except RouterOsError:
                    pass

    try:
        tables = client.get("routing/table") or []
    except RouterOsError:
        tables = []
    for t in tables:
        if is_managed_route_comment(t.get("comment")):
            try:
                client.delete(f"routing/table/{t['.id']}")
            except RouterOsError:
                pass


def apply_routing_manifest(manifest: str, persist: bool, json_mode: bool) -> None:
    try:
        returns, forwards, exits, mss_on = parse_routing_manifest(manifest)
    except ValueError as exc:
        json_fail(json_mode, str(exc))
        return

    cfg = RouterOsConfig()
    client = RouterOsClient(cfg)
    clear_managed_routing(client)

    total = len(returns) + len(forwards) + len(exits)
    if total == 0:
        if persist and os.path.exists(ROUTING_CONF):
            os.remove(ROUTING_CONF)
        json_ok(json_mode, {"return_count": 0, "forward_count": 0, "exit_count": 0, "mss": False, "warnings": []}, ["cleared=true"])
        return

    existing_tables = {(t.get("name") or "") for t in (client.get("routing/table") or [])}
    warnings: list[str] = []

    wg_ifaces: list[str] = []
    v4_cidrs: list[str] = []
    v6_cidrs: list[str] = []

    def add_unique(lst: list[str], val: str) -> None:
        if val not in lst:
            lst.append(val)

    for cidr, iface in returns:
        add_unique(wg_ifaces, iface)
        add_unique(v6_cidrs if is_ipv6_cidr(cidr) else v4_cidrs, cidr)
    for cidr, iface, _, _ in forwards:
        add_unique(wg_ifaces, iface)
        add_unique(v6_cidrs if is_ipv6_cidr(cidr) else v4_cidrs, cidr)
    for cidr, _ in exits:
        add_unique(v6_cidrs if is_ipv6_cidr(cidr) else v4_cidrs, cidr)

    # RETURN rules (placed before FORWARD rules)
    applied_ret = 0
    if returns:
        ensure_routing_table(client, RETURN_TABLE_NAME, existing_tables)
        for cidr, iface in returns:
            route_path = "ipv6/route" if is_ipv6_cidr(cidr) else "ip/route"
            client.put(
                route_path,
                {
                    "dst-address": cidr,
                    "gateway": iface,
                    "routing-table": RETURN_TABLE_NAME,
                    "comment": f"{TAG_PREFIX}route:return",
                },
            )
            client.put(
                "routing/rule",
                {
                    "dst-address": cidr,
                    "action": "lookup-only-in-table",
                    "table": RETURN_TABLE_NAME,
                    "comment": f"{TAG_PREFIX}route:return",
                },
            )
            applied_ret += 1

    # FORWARD rules
    applied_fwd = 0
    for cidr, iface, table_id, _prio in forwards:
        tname = f"{FWD_TABLE_PREFIX}{table_id}"
        ensure_routing_table(client, tname, existing_tables)
        is_v6 = is_ipv6_cidr(cidr)
        route_path = "ipv6/route" if is_v6 else "ip/route"
        default_dst = "::/0" if is_v6 else "0.0.0.0/0"
        client.put(
            route_path,
            {
                "dst-address": default_dst,
                "gateway": iface,
                "routing-table": tname,
                "comment": f"{TAG_PREFIX}route:fwd:{table_id}",
            },
        )
        client.put(
            "routing/rule",
            {
                "src-address": cidr,
                "action": "lookup-only-in-table",
                "table": tname,
                "comment": f"{TAG_PREFIX}route:fwd:{table_id}",
            },
        )
        applied_fwd += 1

    # MSS clamping
    if mss_on:
        for iface in wg_ifaces:
            for mangle_path in ("ip/firewall/mangle", "ipv6/firewall/mangle"):
                try:
                    client.put(
                        mangle_path,
                        {
                            "chain": "forward",
                            "protocol": "tcp",
                            "tcp-flags": "syn",
                            "out-interface": iface,
                            "action": "change-mss",
                            "new-mss": "clamp-to-pmtu",
                            "passthrough": "yes",
                            "comment": f"{TAG_PREFIX}route:mss:{iface}",
                        },
                    )
                except RouterOsError:
                    pass
        try:
            filters = client.get("ip/firewall/filter") or []
            if any(f.get("action") == "fasttrack-connection" and f.get("disabled") not in ("true", True) for f in filters):
                warnings.append("Active FastTrack rule detected on MikroTik; TCP MSS clamping may be bypassed for fasttracked flows")
        except RouterOsError:
            pass

    # EXIT masquerade / NAT66 (resolve WAN interfaces first so they can be added to awg-tunnels-out)
    wan_v4 = cfg.wan_v4 or detect_default_wan(client, ipv6=False)
    wan_v6 = cfg.wan_v6 or detect_default_wan(client, ipv6=True)
    out_ifaces: list[str] = []
    for _, iface, _, _ in forwards:
        add_unique(out_ifaces, iface)

    applied_exit = 0
    for cidr, wan in exits:
        if is_ipv6_cidr(cidr):
            target_wan = wan_v6 if wan == "auto" else wan
            if not target_wan:
                warnings.append(f"IPv6 default route not found for EXIT {cidr} (NAT66 skipped)")
                continue
            add_unique(out_ifaces, target_wan)
            client.put(
                "ipv6/firewall/nat",
                {
                    "chain": "srcnat",
                    "src-address": cidr,
                    "out-interface": target_wan,
                    "action": "masquerade",
                    "comment": f"{TAG_PREFIX}route:exit",
                },
            )
            applied_exit += 1
        else:
            target_wan = wan_v4 if wan == "auto" else wan
            if not target_wan:
                warnings.append(f"IPv4 default route not found for EXIT {cidr} (masquerade skipped)")
                continue
            add_unique(out_ifaces, target_wan)
            client.put(
                "ip/firewall/nat",
                {
                    "chain": "srcnat",
                    "src-address": cidr,
                    "out-interface": target_wan,
                    "action": "masquerade",
                    "comment": f"{TAG_PREFIX}route:exit",
                },
            )
            applied_exit += 1

    # Grouped firewall lists + rules (isolate + forward allow placed before last active forward drop/reject)
    if out_ifaces and (v4_cidrs or v6_cidrs):
        try:
            ensure_interface_list(client, OUT_IFACE_LIST)
            for out_iface in out_ifaces:
                client.put(
                    "interface/list/member",
                    {
                        "list": OUT_IFACE_LIST,
                        "interface": out_iface,
                        "comment": f"{TAG_PREFIX}route:out",
                    },
                )
        except RouterOsError as exc:
            warnings.append(f"Failed to configure interface-list '{OUT_IFACE_LIST}': {exc}")

    for addr_list_path, filter_path, mangle_path, cidrs, fam_label in (
        ("ip/firewall/address-list", "ip/firewall/filter", "ip/firewall/mangle", v4_cidrs, "IPv4"),
        ("ipv6/firewall/address-list", "ipv6/firewall/filter", "ipv6/firewall/mangle", v6_cidrs, "IPv6"),
    ):
        if not cidrs:
            continue
        try:
            for cidr in cidrs:
                client.put(
                    addr_list_path,
                    {
                        "list": CLIENT_ADDR_LIST,
                        "address": cidr,
                        "comment": f"{TAG_PREFIX}route:clients",
                    },
                )
            ensure_mangle_prerouting_bypass(client, mangle_path, fam_label, warnings)
            rules = client.get(filter_path) or []
            anchor_id = find_last_chain_drop_id(rules, "forward")

            isolate_payload: dict[str, Any] = {
                "chain": "forward",
                "src-address-list": CLIENT_ADDR_LIST,
                "dst-address-list": CLIENT_ADDR_LIST,
                "action": "drop",
                "comment": f"{TAG_PREFIX}route:isolate",
            }
            if anchor_id:
                isolate_payload["place-before"] = anchor_id
            client.post(f"{filter_path}/add", isolate_payload)

            if out_ifaces:
                allow_payload: dict[str, Any] = {
                    "chain": "forward",
                    "src-address-list": CLIENT_ADDR_LIST,
                    "out-interface-list": OUT_IFACE_LIST,
                    "action": "accept",
                    "comment": f"{TAG_PREFIX}route:fwd-allow",
                }
                if anchor_id:
                    allow_payload["place-before"] = anchor_id
                client.post(f"{filter_path}/add", allow_payload)
        except RouterOsError as exc:
            warnings.append(f"{fam_label} forward firewall rules skipped: {exc}")

    if persist:
        os.makedirs(STATE_DIR, mode=0o700, exist_ok=True)
        with open(ROUTING_CONF, "w", encoding="utf-8") as fh:
            fh.write(manifest + "\n")
        os.chown(ROUTING_CONF, 0, 0)
        os.chmod(ROUTING_CONF, 0o600)

    json_ok(
        json_mode,
        {
            "return_count": applied_ret,
            "forward_count": applied_fwd,
            "exit_count": applied_exit,
            "mss": mss_on,
            "warnings": warnings,
        },
        [f"return_count={applied_ret}", f"forward_count={applied_fwd}", f"exit_count={applied_exit}", f"mss={str(mss_on).lower()}"],
    )


def cmd_route(args: list[str]) -> None:
    sub = args[0] if args else "status"
    rest = args[1:] if args else []
    json_mode = "--json" in rest

    if sub == "sync":
        try:
            opts, _ = parse_opts(rest)
        except ValueError as exc:
            json_fail(json_mode, str(exc))
            return
        manifest = ""
        if "--manifest-b64" in opts:
            b64 = opts["--manifest-b64"]
            if b64:
                try:
                    manifest = base64.b64decode(b64).decode("utf-8")
                except Exception:
                    json_fail(json_mode, "invalid base64 in --manifest-b64")
        else:
            manifest = sys.stdin.read()
        apply_routing_manifest(manifest, persist=True, json_mode=json_mode)
    elif sub == "apply":
        if not os.path.isfile(ROUTING_CONF):
            json_ok(json_mode, {"return_count": 0, "forward_count": 0, "exit_count": 0, "mss": False, "warnings": ["no persisted routing.conf found"]})
            return
        with open(ROUTING_CONF, "r", encoding="utf-8") as fh:
            apply_routing_manifest(fh.read(), persist=False, json_mode=json_mode)
    elif sub == "clear":
        cfg = RouterOsConfig()
        client = RouterOsClient(cfg)
        clear_managed_routing(client)
        if os.path.exists(ROUTING_CONF):
            os.remove(ROUTING_CONF)
        json_ok(json_mode, {"cleared": True}, ["cleared=true"])
    elif sub == "status":
        cfg = RouterOsConfig()
        client = RouterOsClient(cfg)
        rules = [r for r in (client.get("routing/rule") or []) if is_managed_comment(r.get("comment"))]
        rule_v4 = sum(1 for r in rules if ":" not in (r.get("src-address") or r.get("dst-address") or ""))
        rule_v6 = sum(1 for r in rules if ":" in (r.get("src-address") or r.get("dst-address") or ""))
        wan_v4 = cfg.wan_v4 or detect_default_wan(client, ipv6=False)
        wan_v6 = cfg.wan_v6 or detect_default_wan(client, ipv6=True)
        has_conf = os.path.isfile(ROUTING_CONF) and os.path.getsize(ROUTING_CONF) > 0
        warnings: list[str] = []
        if has_conf and not wan_v6:
            warnings.append("IPv6 default route not found on MikroTik")
        json_ok(
            json_mode,
            {
                "has_config": has_conf,
                "ip_forward_v4": True,
                "ip_forward_v6": True,
                "nft_table_present": bool(rules),
                "service_enabled": True,
                "rule_count_v4": rule_v4,
                "rule_count_v6": rule_v6,
                "default_wan_v4": wan_v4,
                "default_wan_v6": wan_v6,
                "warnings": warnings,
            },
        )
    else:
        json_fail(json_mode, f"unknown route subcommand: '{sub}'")


def cmd_ping(args: list[str]) -> None:
    json_mode = "--json" in args
    try:
        opts, _ = parse_opts(args)
    except ValueError as exc:
        json_fail(json_mode, str(exc))
        return

    target = opts.get("--target", "")
    count_s = opts.get("--count", "2")
    try:
        ipaddress.ip_address(target)
    except ValueError:
        json_fail(json_mode, f"invalid target IP: '{target}'")
    if not count_s.isdigit() or not (1 <= int(count_s) <= 10):
        json_fail(json_mode, f"invalid count: '{count_s}'")

    cfg = RouterOsConfig()
    client = RouterOsClient(cfg)
    rows = client.post("ping", {"address": target, "count": count_s}) or []
    rtts: list[float] = []
    sent = len(rows) if isinstance(rows, list) else 0
    for row in rows if isinstance(rows, list) else []:
        ms = parse_ros_rtt_ms(row.get("time"))
        if ms is not None:
            rtts.append(ms)
    loss = round(((sent - len(rtts)) / sent) * 100.0, 1) if sent > 0 else 100.0
    avg_rtt = round(sum(rtts) / len(rtts), 2) if rtts else None
    reachable = len(rtts) > 0
    json_ok(
        json_mode,
        {"target": target, "reachable": reachable, "avg_rtt_ms": avg_rtt, "packet_loss_pct": loss},
        [f"target={target}", f"reachable={str(reachable).lower()}", f"avg_rtt_ms={avg_rtt}", f"packet_loss_pct={loss}"],
    )


def clear_bench_rules(client: RouterOsClient) -> None:
    for path in (
        "ip/firewall/mangle",
        "routing/rule",
        "ip/firewall/filter",
        "ip/firewall/nat",
    ):
        try:
            items = client.get(path) or []
        except RouterOsError:
            continue
        for item in items:
            if is_bench_comment(item.get("comment")):
                rid = item.get(".id")
                if isinstance(rid, str) and rid:
                    try:
                        client.delete(f"{path}/{rid}")
                    except RouterOsError:
                        pass


def resolve_wg_iface_for_ipv4(client: RouterOsClient, bind_ip: str, target_ip: str) -> tuple[str, str]:
    target_addr = ipaddress.IPv4Address(target_ip)
    bind_addr = ipaddress.IPv4Address(bind_ip) if bind_ip else None

    wg_ifaces: set[str] = set()
    for iface in client.get("interface/wireguard") or []:
        if not is_managed_comment(iface.get("comment")):
            continue
        if iface.get("disabled") in ("true", True):
            continue
        name = (iface.get("name") or "").strip()
        if name:
            wg_ifaces.add(name)

    for addr_obj in client.get("ip/address") or []:
        if addr_obj.get("disabled") in ("true", True):
            continue
        iname = (addr_obj.get("interface") or "").strip()
        if iname not in wg_ifaces:
            continue
        raw_addr = (addr_obj.get("address") or "").strip()
        if not raw_addr or "/" not in raw_addr:
            continue
        try:
            iface_ip = ipaddress.IPv4Interface(raw_addr)
        except ValueError:
            continue
        if bind_addr is not None:
            if iface_ip.ip == bind_addr:
                return iname, str(iface_ip.ip)
        else:
            if target_addr in iface_ip.network:
                return iname, str(iface_ip.ip)

    if bind_addr is not None:
        raise RouterOsError(f"No active managed WireGuard interface found with IPv4 address '{bind_ip}'")
    raise RouterOsError(f"No active managed WireGuard interface found whose subnet contains '{target_ip}'")


def resolve_relay_route_v4(mt_host: str, target_ip: str) -> tuple[str, str, bool]:
    try:
        mt_lan_ip = socket.gethostbyname(mt_host)
    except OSError as exc:
        raise RouterOsError(f"Failed to resolve MikroTik host '{mt_host}' to IPv4: {exc}") from exc

    r_mt = subprocess.run(
        ["ip", "-4", "route", "get", mt_lan_ip],
        capture_output=True,
        text=True,
        timeout=5,
    )
    if r_mt.returncode != 0:
        raise RouterOsError(f"Failed to determine route to MikroTik ({mt_lan_ip}): {r_mt.stderr.strip()}")
    m_src = re.search(r"\bsrc\s+([0-9.]+)\b", r_mt.stdout)
    if not m_src:
        raise RouterOsError(f"Could not determine relay source IPv4 for route to {mt_lan_ip}: {r_mt.stdout.strip()}")
    relay_ip = m_src.group(1)

    r_tgt = subprocess.run(
        ["ip", "-4", "route", "get", target_ip],
        capture_output=True,
        text=True,
        timeout=5,
    )
    needs_route = True
    if r_tgt.returncode == 0:
        m_via = re.search(r"\bvia\s+([0-9.]+)\b", r_tgt.stdout)
        if m_via and m_via.group(1) == mt_lan_ip:
            needs_route = False

    return mt_lan_ip, relay_ip, needs_route


def setup_bench_rules_v4(
    client: RouterOsClient,
    tag: str,
    relay_ip: str,
    target_ip: str,
    wg_iface: str,
    mt_tunnel_ip: str,
) -> None:
    # 1. Mangle prerouting bypass (only if active mark-routing rules exist)
    try:
        mangle_rules = client.get("ip/firewall/mangle") or []
    except RouterOsError:
        mangle_rules = []
    has_mark_routing = any(
        r.get("chain") == "prerouting"
        and r.get("action") == "mark-routing"
        and r.get("disabled") not in ("true", True)
        and r.get("dynamic") not in ("true", True)
        for r in mangle_rules
    )
    if has_mark_routing:
        first_mangle_id = next(
            (
                r.get(".id")
                for r in mangle_rules
                if r.get("chain") == "prerouting"
                and r.get("dynamic") not in ("true", True)
                and isinstance(r.get(".id"), str)
                and r.get(".id")
            ),
            None,
        )
        mangle_payload: dict[str, Any] = {
            "chain": "prerouting",
            "src-address": relay_ip,
            "dst-address": target_ip,
            "action": "accept",
            "comment": tag,
        }
        if first_mangle_id:
            mangle_payload["place-before"] = first_mangle_id
        client.post("ip/firewall/mangle/add", mangle_payload)

    # 2. Routing rule -> main table (strictly /32 -> /32)
    routing_rules = client.get("routing/rule") or []
    first_rr_id = next(
        (
            r.get(".id")
            for r in routing_rules
            if r.get("dynamic") not in ("true", True)
            and isinstance(r.get(".id"), str)
            and r.get(".id")
        ),
        None,
    )
    rr_payload: dict[str, Any] = {
        "src-address": f"{relay_ip}/32",
        "dst-address": f"{target_ip}/32",
        "action": "lookup-only-in-table",
        "table": "main",
        "comment": tag,
    }
    if first_rr_id:
        rr_payload["place-before"] = first_rr_id
    client.post("routing/rule/add", rr_payload)

    # 3. Forward filter rules (before last active drop/reject)
    filter_rules = client.get("ip/firewall/filter") or []
    anchor_id = find_last_chain_drop_id(filter_rules, "forward")
    fwd_out: dict[str, Any] = {
        "chain": "forward",
        "src-address": relay_ip,
        "dst-address": target_ip,
        "out-interface": wg_iface,
        "action": "accept",
        "comment": tag,
    }
    fwd_in: dict[str, Any] = {
        "chain": "forward",
        "src-address": target_ip,
        "dst-address": relay_ip,
        "in-interface": wg_iface,
        "connection-state": "established,related",
        "action": "accept",
        "comment": tag,
    }
    if anchor_id:
        fwd_out["place-before"] = anchor_id
        fwd_in["place-before"] = anchor_id
    client.post("ip/firewall/filter/add", fwd_out)
    client.post("ip/firewall/filter/add", fwd_in)

    # 4. Source NAT (strictly /32 -> /32 out via wg_iface -> mt_tunnel_ip)
    nat_rules = client.get("ip/firewall/nat") or []
    first_nat_id = next(
        (
            r.get(".id")
            for r in nat_rules
            if r.get("chain") == "srcnat"
            and r.get("dynamic") not in ("true", True)
            and isinstance(r.get(".id"), str)
            and r.get(".id")
        ),
        None,
    )
    nat_payload: dict[str, Any] = {
        "chain": "srcnat",
        "src-address": relay_ip,
        "dst-address": target_ip,
        "out-interface": wg_iface,
        "action": "src-nat",
        "to-addresses": mt_tunnel_ip,
        "comment": tag,
    }
    if first_nat_id:
        nat_payload["place-before"] = first_nat_id
    client.post("ip/firewall/nat/add", nat_payload)


def cmd_iperf3_client(args: list[str]) -> None:
    json_mode = "--json" in args
    try:
        opts, _ = parse_opts(args)
    except ValueError as exc:
        json_fail(json_mode, str(exc))
        return

    target = opts.get("--target", "").strip()
    bind = opts.get("--bind", "").strip()
    port_s = opts.get("--port", "5201").strip()
    protocol = opts.get("--protocol", "tcp").strip()
    direction = opts.get("--direction", "forward").strip()
    duration_s = opts.get("--duration", "5").strip()
    length = opts.get("--length", "").strip()
    bitrate = opts.get("--bitrate", "").strip()
    parallel_s = opts.get("--parallel", "1").strip()

    if not shutil.which("iperf3"):
        json_fail(json_mode, "iperf3 is not installed on MikroTik relay host")
        return
    if not shutil.which("ip"):
        json_fail(json_mode, "ip utility is not installed on MikroTik relay host")
        return

    try:
        target_addr = ipaddress.ip_address(target)
    except ValueError:
        json_fail(json_mode, f"invalid target IP: '{target}'")
        return
    if target_addr.version != 4:
        json_fail(json_mode, "IPv6 iperf3 benchmark is not supported on MikroTik relay (use IPv4)")
        return

    if bind:
        try:
            bind_addr = ipaddress.ip_address(bind)
        except ValueError:
            json_fail(json_mode, f"invalid bind IP: '{bind}'")
            return
        if bind_addr.version != 4:
            json_fail(json_mode, "IPv6 iperf3 benchmark is not supported on MikroTik relay (use IPv4)")
            return

    if not port_s.isdigit() or not (1024 <= int(port_s) <= 65535):
        json_fail(json_mode, f"invalid port: '{port_s}'")
        return
    if protocol not in ("tcp", "udp"):
        json_fail(json_mode, f"invalid protocol: '{protocol}'")
        return
    if direction not in ("forward", "reverse", "bidir"):
        json_fail(json_mode, f"invalid direction: '{direction}'")
        return
    if not duration_s.isdigit() or not (1 <= int(duration_s) <= 60):
        json_fail(json_mode, f"invalid duration: '{duration_s}'")
        return
    if not parallel_s.isdigit() or not (1 <= int(parallel_s) <= 16):
        json_fail(json_mode, f"invalid parallel streams: '{parallel_s}'")
        return
    if length and not LENGTH_RE.match(length):
        json_fail(json_mode, f"invalid packet length: '{length}'")
        return
    if bitrate and not BITRATE_RE.match(bitrate):
        json_fail(json_mode, f"invalid bitrate: '{bitrate}'")
        return

    duration = int(duration_s)
    cfg = RouterOsConfig()
    client = RouterOsClient(cfg)

    wg_iface, mt_tunnel_ip = resolve_wg_iface_for_ipv4(client, bind, target)
    mt_lan_ip, relay_ip, needs_route = resolve_relay_route_v4(cfg.host, target)

    # Clear any orphaned bench rules from a previously crashed run
    clear_bench_rules(client)

    tag = f"{BENCH_TAG_PREFIX}{uuid.uuid4().hex[:8]}"
    route_added = False
    proc: subprocess.Popen[str] | None = None
    interrupted = False

    def _handle_signal(_signum: int, _frame: Any) -> None:
        nonlocal interrupted
        interrupted = True
        if proc is not None and proc.poll() is None:
            try:
                proc.terminate()
            except OSError:
                pass

    prev_handlers: dict[int, Any] = {}
    for sig in (signal.SIGTERM, signal.SIGINT, signal.SIGHUP):
        try:
            prev_handlers[sig] = signal.getsignal(sig)
            signal.signal(sig, _handle_signal)
        except (OSError, ValueError):
            pass

    cmd = [
        "iperf3",
        "-c", target,
        "-B", relay_ip,
        "-p", port_s,
        "-t", duration_s,
        "-P", parallel_s,
        "--connect-timeout", "5000",
    ]
    if json_mode:
        cmd.append("-J")
    if protocol == "udp":
        cmd.append("-u")
    if direction == "reverse":
        cmd.append("-R")
    elif direction == "bidir":
        cmd.append("--bidir")
    if length:
        cmd.extend(["-l", length])
    if bitrate:
        cmd.extend(["-b", bitrate])

    out = ""
    err_out = ""
    rc = 1
    hard_timeout = duration + 25

    try:
        setup_bench_rules_v4(client, tag, relay_ip, target, wg_iface, mt_tunnel_ip)
        if needs_route:
            r_add = subprocess.run(
                ["ip", "-4", "route", "replace", f"{target}/32", "via", mt_lan_ip],
                capture_output=True,
                text=True,
                timeout=5,
            )
            if r_add.returncode != 0:
                raise RouterOsError(f"Failed to add temporary route {target}/32 via {mt_lan_ip}: {r_add.stderr.strip()}")
            route_added = True

        proc = subprocess.Popen(cmd, stdout=subprocess.PIPE, stderr=subprocess.PIPE, text=True)
        try:
            out, err_out = proc.communicate(timeout=hard_timeout)
            rc = proc.returncode or 0
        except subprocess.TimeoutExpired:
            proc.kill()
            out, err_out = proc.communicate()
            rc = 124
            if not err_out:
                err_out = f"iperf3 timed out after {hard_timeout}s"
    finally:
        if route_added:
            try:
                subprocess.run(
                    ["ip", "-4", "route", "del", f"{target}/32", "via", mt_lan_ip],
                    capture_output=True,
                    text=True,
                    timeout=5,
                )
            except Exception:
                pass
        clear_bench_rules(client)
        for sig, prev in prev_handlers.items():
            try:
                signal.signal(sig, prev)
            except (OSError, ValueError):
                pass

    if interrupted and not out:
        json_fail(json_mode, "iperf3 benchmark interrupted")
        return

    trimmed_start = out.lstrip()
    if json_mode:
        if trimmed_start.startswith("{") or '"end"' in out or '"error"' in out:
            sys.stdout.write(out if out.endswith("\n") else out + "\n")
            sys.exit(0 if '"end"' in out else (rc if rc != 0 else 1))
        err_msg = err_out.strip() or out.strip() or f"iperf3 client failed with exit code {rc}"
        json_fail(True, err_msg)
    else:
        if out:
            sys.stdout.write(out if out.endswith("\n") else out + "\n")
        if err_out:
            sys.stderr.write(err_out if err_out.endswith("\n") else err_out + "\n")
        sys.exit(rc)


def main(argv: list[str]) -> None:
    if len(argv) < 2 or argv[1] in ("-h", "--help"):
        print("Usage: sudo awg-master-mikrotik <status|info|self-update|wg|route|ping|iperf3-client> [args...]")
        sys.exit(0)
    if argv[1] in ("-v", "--version"):
        print(f"awg-master-mikrotik {SCRIPT_VERSION}")
        sys.exit(0)

    if os.geteuid() != 0:
        sys.stderr.write("Error: awg-master-mikrotik must be run as root (via sudo).\n")
        sys.exit(1)

    cmd = argv[1]
    rest = argv[2:]
    json_mode = "--json" in rest

    try:
        if cmd == "status":
            cmd_status(json_mode)
        elif cmd == "info":
            cmd_info(rest)
        elif cmd == "self-update":
            cmd_self_update(rest)
        elif cmd == "wg":
            sub = rest[0] if rest else ""
            sub_args = rest[1:]
            if sub == "key-ensure":
                cmd_wg_key_ensure(sub_args)
            elif sub == "create":
                cmd_wg_create(sub_args)
            elif sub == "set-peer":
                cmd_wg_set_peer(sub_args)
            elif sub == "set-transit":
                cmd_wg_set_transit(sub_args)
            elif sub == "ingress-sync":
                cmd_wg_ingress_sync(sub_args)
            elif sub == "delete":
                cmd_wg_delete(sub_args)
            elif sub == "status":
                cmd_wg_status(sub_args)
            else:
                json_fail(json_mode, f"unknown wg subcommand: '{sub}'")
        elif cmd == "route":
            cmd_route(rest)
        elif cmd == "ping":
            cmd_ping(rest)
        elif cmd == "awg":
            json_fail(json_mode, "AmneziaWG is not natively supported on MikroTik RouterOS")
        elif cmd == "iperf3-client":
            cmd_iperf3_client(rest)
        elif cmd == "iperf3-server":
            json_fail(json_mode, "iperf3-server is not supported on MikroTik relay; run iperf3-server on the Linux peer")
        else:
            json_fail(json_mode, f"unknown command: '{cmd}'")
    except RouterOsError as exc:
        json_fail(json_mode, str(exc))
    except Exception as exc:
        json_fail(json_mode, str(exc))


if __name__ == "__main__":
    main(sys.argv)
