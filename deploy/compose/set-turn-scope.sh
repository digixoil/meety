#!/usr/bin/env bash
# Hardened TURN (optional): LiveKit's embedded TURN relays only to LiveKit's media ports at this
# server's address (doc/deployment.md and doc/security.md, TURN).
#
# TURN levels: off (MEETY_TURN_ENABLED=false); standard, the default, needs nothing: LiveKit's
# built-in rules, under which anyone in a meeting gets TURN credentials and can relay UDP from
# this server to any public address; hardened, set by this script. It writes one media address to
# .env for both what LiveKit advertises (MEETY_RTC_NODE_IP, with MEETY_RTC_USE_EXTERNAL_IP=false so
# LiveKit does not discover another one) and the TURN peer lists (MEETY_TURN_DENY_PEER_CIDRS,
# MEETY_TURN_ALLOW_PEER_CIDRS), so the two cannot drift apart. Nothing changes until it runs.
#
# Usage (from deploy/compose, with .env in place):
#   ./set-turn-scope.sh 203.0.113.10      a fixed address (public, or the LAN address of a LAN-only server)
#   ./set-turn-scope.sh --discover        the public address as LiveKit would discover it (STUN)
#   add --apply to recreate LiveKit when .env changed (ends active meetings)
#   ./set-turn-scope.sh --print 203.0.113.10 | --print --discover   lines for livekit.yaml (Kubernetes)
#
# A changing public address: run "./set-turn-scope.sh --discover --apply" on a schedule (cron,
# systemd timer). It changes nothing while the address is unchanged. Until it runs after a change,
# TURN refuses the new address and can still reach the old one, on LiveKit's media ports only.
# Discovery asks two STUN servers that must agree and accepts only a public address; otherwise it
# changes nothing, never falls back to standard TURN, and exits with 3.
# STUN servers: MEETY_TURN_STUN_SERVERS (comma-separated host:port), default LiveKit's own.
#
# Back to standard: remove the two MEETY_TURN_*_PEER_CIDRS lines from .env, restore
# MEETY_RTC_USE_EXTERNAL_IP and MEETY_RTC_NODE_IP from the preset, docker compose up -d --wait.
# Exit codes: 0 written or unchanged, 1 usage or unusable address, 2 no python3, 3 discovery failed.
set -euo pipefail

cd "$(dirname "${BASH_SOURCE[0]}")"
command -v python3 >/dev/null || { echo "needs python3" >&2; exit 2; }

print_only=false apply=false source=""
for argument in "$@"; do
  case "$argument" in
    --print) print_only=true ;;
    --apply) apply=true ;;
    --discover) source=discover ;;
    -*) echo "unknown option: $argument" >&2; exit 1 ;;
    *) source="$argument" ;;
  esac
done
[ -n "$source" ] || { echo "usage: ./set-turn-scope.sh <IPv4 address> | --discover  [--apply | --print]" >&2; exit 1; }
if [ "$print_only" = true ] && [ "$apply" = true ]; then
  echo "--print only prints the lines and changes nothing; use --apply without --print to write .env" >&2; exit 1
fi
[ "$print_only" = true ] || [ -f .env ] || { echo "no .env here: copy a preset first" >&2; exit 1; }
stun_servers="${MEETY_TURN_STUN_SERVERS:-}"
if [ -z "$stun_servers" ] && [ -f .env ]; then
  stun_servers="$(sed -n 's/^MEETY_TURN_STUN_SERVERS=//p' .env | tail -1)"
fi

set +e
python3 - "$source" "$print_only" "${stun_servers:-global.stun.twilio.com:3478,stun.l.google.com:19302,stun1.l.google.com:19302}" <<'PY'
import ipaddress, os, socket, struct, sys

source, print_only, stun_servers = sys.argv[1], sys.argv[2] == "true", sys.argv[3]

# LiveKit's restricted IPv4 ranges (pkg/service/turnrelay.go, v1.13.11): TURN refuses them as
# peers unless allow_restricted_peer_cidrs lists them.
RESTRICTED = [ipaddress.ip_network(n) for n in ("0.0.0.0/8", "10.0.0.0/8", "100.64.0.0/10", "127.0.0.0/8",
              "169.254.0.0/16", "172.16.0.0/12", "192.168.0.0/16", "198.18.0.0/15", "224.0.0.0/4", "240.0.0.0/4")]
# Never a media address of this server.
UNUSABLE = [ipaddress.ip_network(n) for n in ("0.0.0.0/8", "127.0.0.0/8", "169.254.0.0/16", "224.0.0.0/4", "240.0.0.0/4")]

def fail(message, code=1):
    print(message, file=sys.stderr)
    sys.exit(code)

def stun(server):
    """Public address of this host as the STUN server sees it (RFC 5389 Binding request, UDP/IPv4)."""
    host, _, port = server.strip().rpartition(":")
    transaction = os.urandom(12)
    request = struct.pack("!HHI", 0x0001, 0, 0x2112A442) + transaction
    with socket.socket(socket.AF_INET, socket.SOCK_DGRAM) as udp:
        udp.settimeout(3)
        udp.sendto(request, (socket.gethostbyname(host), int(port)))
        data, _ = udp.recvfrom(2048)
    if len(data) < 20 or data[8:20] != transaction or struct.unpack("!H", data[:2])[0] != 0x0101:
        raise ValueError("not a Binding success response")
    offset = 20
    while offset + 4 <= len(data):
        kind, length = struct.unpack("!HH", data[offset:offset + 4])
        value = data[offset + 4:offset + 4 + length]
        if kind in (0x0020, 0x0001) and len(value) >= 8 and value[1] == 0x01:
            raw = struct.unpack("!I", value[4:8])[0]
            return ipaddress.IPv4Address(raw ^ 0x2112A442 if kind == 0x0020 else raw)
        offset += 4 + length + (-length % 4)
    raise ValueError("no mapped address in the response")

if source == "discover":
    answers, errors = [], []
    for server in stun_servers.split(","):
        try:
            answers.append(stun(server))
        except (OSError, ValueError) as error:
            errors.append(f"{server.strip()}: {error}")
        if len(answers) == 2:
            break
    if not answers:
        fail("discovery failed, nothing changed: " + "; ".join(errors), 3)
    if len(set(answers)) > 1:
        fail(f"STUN servers disagree ({', '.join(map(str, answers))}), nothing changed: set the address explicitly", 3)
    node = answers[0]
    if any(node in r for r in RESTRICTED):
        fail(f"STUN reports {node}, not a public address (carrier-grade NAT?), nothing changed", 3)
else:
    try:
        node = ipaddress.IPv4Address(source)
    except ValueError:
        fail("not an IPv4 address: " + source)
    if any(node in r for r in UNUSABLE):
        fail(f"not a usable media address: {node}")

keep = ipaddress.ip_network(f"{node}/32")
deny = sorted(ipaddress.ip_network("0.0.0.0/0").address_exclude(keep))
quote = lambda nets: "[" + ", ".join(f'"{n}"' for n in nets) + "]"
deny_value = quote([*deny, "::/0"])
allow_value = quote([keep] if any(node in r for r in RESTRICTED) else [])

if print_only:
    print(f"# Hardened TURN for media address {node} (deploy/compose/set-turn-scope.sh)")
    print("rtc:")
    print(f"  node_ip: {node}")
    print("  use_external_ip: false")
    print("turn:")
    print(f"  deny_peer_cidrs: {deny_value}")
    print(f"  allow_restricted_peer_cidrs: {allow_value}")
    sys.exit(0)

values = {
    "MEETY_RTC_NODE_IP": str(node),
    "MEETY_RTC_USE_EXTERNAL_IP": "false",
    "MEETY_TURN_DENY_PEER_CIDRS": f"'{deny_value}'",
    "MEETY_TURN_ALLOW_PEER_CIDRS": f"'{allow_value}'",
}
lines = open(".env").read().splitlines()
current = {l.split("=", 1)[0]: l.split("=", 1)[1] for l in lines if "=" in l and not l.startswith("#")}
if all(current.get(k) == v for k, v in values.items()):
    print(f"hardened TURN for {node}: unchanged")
    sys.exit(10)
seen, output = set(), []
# A commented placeholder ("# MEETY_TURN_DENY_PEER_CIDRS=") takes the value when the name is not set,
# so the values land in the template's TURN section instead of at the end of the file.
placeholder = lambda line: line.lstrip("#").strip().split("=", 1)[0] if line.startswith("#") and "=" in line else None
for line in lines:
    name = line.split("=", 1)[0] if "=" in line and not line.startswith("#") else None
    if name is None and placeholder(line) in values and placeholder(line) not in current:
        name = placeholder(line)
    if name in values:
        if name not in seen:
            output.append(f"{name}={values[name]}")
        seen.add(name)
    else:
        output.append(line)
output += [f"{k}={v}" for k, v in values.items() if k not in seen]
# One atomic replacement that keeps the file's permissions (.env holds secrets).
temporary = ".env.turn-scope.tmp"
fd = os.open(temporary, os.O_WRONLY | os.O_CREAT | os.O_TRUNC, os.stat(".env").st_mode & 0o777)
with os.fdopen(fd, "w") as f:
    f.write("\n".join(output) + "\n")
os.replace(temporary, ".env")
previous = current.get("MEETY_RTC_NODE_IP") or "-"
print(f"hardened TURN for {node} written to {os.getcwd()}/.env (media address before: {previous})")
PY
status=$?
set -e

case "$status" in
  0)
    [ "$print_only" = true ] && exit 0
    if [ "$apply" = true ]; then
      docker compose up -d --wait
    else
      echo "apply with: docker compose up -d --wait   (recreates LiveKit; ends active meetings)"
    fi
    ;;
  10) exit 0 ;;   # unchanged
  *) exit "$status" ;;
esac
