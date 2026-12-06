#!/usr/bin/env bash
# Limits LiveKit's embedded TURN to relaying to LiveKit itself.
#
# Without a limit, anyone who can join a meeting gets TURN credentials and can relay UDP from this
# server to any public address, and the relay keeps working after the credentials expire. This
# script writes the TURN peer lists for the server's media address: every other address is denied,
# so relays reach only LiveKit's media ports. Until it has run, compose.yaml denies every peer and
# TURN relays nothing (direct media is not affected).
#
# The address is the one LiveKit advertises to browsers: the server's public IPv4 address (or its
# LAN address on a LAN-only server). If that address changes, run the script again and restart.
#
# Usage (from deploy/compose, with .env in place):
#   ./set-turn-scope.sh                 use MEETY_RTC_NODE_IP from .env
#   ./set-turn-scope.sh 203.0.113.10    use this address
#   ./set-turn-scope.sh --print 203.0.113.10   print the livekit.yaml lines (Kubernetes) instead
# Then: docker compose up -d --wait   (restarts LiveKit)
set -euo pipefail

cd "$(dirname "${BASH_SOURCE[0]}")"
command -v python3 >/dev/null || { echo "needs python3" >&2; exit 2; }

print_only=false
if [ "${1:-}" = "--print" ]; then
  print_only=true
  shift
fi

address="${1:-}"
if [ -z "$address" ] && [ "$print_only" = false ] && [ -f .env ]; then
  address="$(sed -n 's/^MEETY_RTC_NODE_IP=//p' .env | tail -1)"
fi
[ -n "$address" ] || { echo "pass the server's media address: ./set-turn-scope.sh <public IPv4 address>" >&2; exit 1; }

# deny: every IPv4 range except the address, and all of IPv6; allow: the address itself when it
# lies in a range LiveKit refuses by default (private, loopback, CGNAT, ...).
lists="$(python3 - "$address" <<'PY'
import ipaddress, sys
try:
    node = ipaddress.IPv4Address(sys.argv[1])
except ValueError:
    sys.exit("not an IPv4 address: " + sys.argv[1])
if node.is_unspecified or node.is_multicast:
    sys.exit("not a usable media address: " + sys.argv[1])
keep = ipaddress.ip_network(f"{node}/32")
deny = sorted(ipaddress.ip_network("0.0.0.0/0").address_exclude(keep))
# LiveKit's restricted IPv4 ranges (pkg/service/turnrelay.go, v1.13.11)
restricted_ranges = ["0.0.0.0/8", "10.0.0.0/8", "100.64.0.0/10", "127.0.0.0/8", "169.254.0.0/16",
                     "172.16.0.0/12", "192.168.0.0/16", "198.18.0.0/15", "224.0.0.0/4", "240.0.0.0/4"]
restricted = any(node in ipaddress.ip_network(r) for r in restricted_ranges)
quote = lambda nets: "[" + ", ".join(f'"{n}"' for n in nets) + "]"
print(quote([*deny, "::/0"]))
print(quote([keep] if restricted else []))
PY
)"
deny="$(sed -n 1p <<<"$lists")"
allow="$(sed -n 2p <<<"$lists")"

if [ "$print_only" = true ]; then
  echo "  # TURN relays only to LiveKit itself at $address (deploy/compose/set-turn-scope.sh)"
  echo "  deny_peer_cidrs: $deny"
  echo "  allow_restricted_peer_cidrs: $allow"
  exit 0
fi

[ -f .env ] || { echo "no .env here: copy a preset first" >&2; exit 1; }
set_value() {
  if grep -q "^$1=" .env; then
    python3 - "$1" "$2" <<'PY'
import sys
name, value = sys.argv[1], sys.argv[2]
lines = open(".env").read().splitlines()
open(".env", "w").write("\n".join(f"{name}={value}" if l.startswith(name + "=") else l for l in lines) + "\n")
PY
  else
    printf '%s=%s\n' "$1" "$2" >> .env
  fi
}
set_value MEETY_TURN_DENY_PEER_CIDRS "'$deny'"
set_value MEETY_TURN_ALLOW_PEER_CIDRS "'$allow'"
echo "TURN relay scope for $address written to $(pwd)/.env"
echo "apply with: docker compose up -d --wait"
