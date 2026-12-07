#!/usr/bin/env bash
# TURN checks: generator tests, and throwaway containers on private Docker networks; never a deployment.
#
#   generator  deploy/compose/set-turn-scope.sh without Docker (ci/turn-scope-test.py): exact peer
#              lists, atomic .env changes, discovery against fake STUN servers. Also runs in CI.
#   scope      LiveKit configured from deploy/compose/compose.yaml, probed with ci/turn-probe (TURN
#              credentials from the test key pair, datagrams through a relay to listening peers):
#              standard TURN (the default; also the control that shows the original exposure),
#              hardened TURN, a stale address after an address change, a LAN-only server in both
#              modes, and discovery against LiveKit's own STUN.
#   relay      browsers forced onto TURN (iceTransportPolicy relay) in a real meeting on the
#              local-traefik stack built from this checkout, over TURN/UDP and over TURN/TLS through
#              Traefik on 443 (tests/turn-relay.spec.ts): standard TURN at a public-range address of
#              the Docker host, hardened TURN at this machine's LAN address; both relayed back to
#              LiveKit through the published port, as on a server.
#
# Usage: ci/turn-check.sh [generator|scope|relay|all]   (default: all). scope and relay need Docker with
#        Compose v2; relay also needs Node.js, host port 443 free and a LAN address (set-local-ip.sh).
set -euo pipefail

root="$(cd "$(dirname "${BASH_SOURCE[0]}")/.." && pwd)"
compose_dir="$root/deploy/compose"
mode="${1:-all}"
work="$(mktemp -d)"
key="turncheck-key"
secret="turncheck-secret-0123456789-0123456789-0123"
failed=0

ok() { printf 'ok    %s\n' "$1"; }
fail() { printf 'FAIL  %s\n' "$1"; failed=1; }
expect_line() { if grep -q -- "$2" <<<"$3"; then ok "$1"; else fail "$1"; printf '%s\n' "$3" | sed 's/^/      /'; fi; }

# A Compose .env for a server with TURN at the given media address: standard (no peer lists), or
# hardened as set-turn-scope.sh writes it (run on a copy, never on deploy/compose/.env).
write_env() {   # file, preset, address, standard|hardened [extra lines]
  local file="$1" preset="$2" address="$3" level="$4" scratch="$work/generator"
  sed -e '/^MEETY_RTC_NODE_IP=/d' -e '/^MEETY_RTC_USE_EXTERNAL_IP=/d' -e '/^MEETY_TURN_ENABLED=/d' -e '/^MEETY_LIVEKIT_API_/d' \
    "$compose_dir/presets/$preset.env.example" > "$file"
  printf 'MEETY_RTC_NODE_IP=%s\nMEETY_RTC_USE_EXTERNAL_IP=false\nMEETY_TURN_ENABLED=true\nMEETY_LIVEKIT_API_KEY=%s\nMEETY_LIVEKIT_API_SECRET=%s\n' \
    "$address" "$key" "$secret" >> "$file"
  shift 4
  [ "$#" -gt 0 ] && printf '%s\n' "$@" >> "$file"
  if [ "$level" = hardened ]; then
    rm -rf "$scratch" && mkdir -p "$scratch"
    cp "$compose_dir/set-turn-scope.sh" "$file" "$scratch/" && mv "$scratch/$(basename "$file")" "$scratch/.env"
    "$scratch/set-turn-scope.sh" "$address" >/dev/null
    cp "$scratch/.env" "$file"
  fi
}

# LiveKit's image and configuration as compose.yaml renders them for that .env.
render_livekit_config() {   # standard|hardened, media address
  write_env "$work/env" local-full "$2" "$1"
  docker compose --project-directory "$compose_dir" -f "$compose_dir/compose.yaml" --env-file "$work/env" config --format json \
    | python3 -c 'import json, sys; s = json.load(sys.stdin)["services"]["livekit"]; print(s["image"]); print(s["environment"]["LIVEKIT_CONFIG"], end="")' \
    > "$work/rendered"
  livekit_image="$(head -1 "$work/rendered")"
  tail -n +2 "$work/rendered" > "$work/livekit.yaml"
}

start_livekit() {   # network, address
  docker rm -f tc-livekit tc-peer1 tc-peer2 tc-local tc-stale tc-stale-media >/dev/null 2>&1 || true
  docker run -d --name tc-livekit --network "$1" --ip "$2" --user 65532:65532 --read-only --cap-drop ALL \
    -e LIVEKIT_CONFIG="$(cat "$work/livekit.yaml")" "$livekit_image" >/dev/null
  docker run -d --name tc-local --network container:tc-livekit meety-turn-probe -listen :9999 >/dev/null
  for _ in $(seq 1 30); do docker logs tc-livekit 2>&1 | grep -q "Starting TURN server" && return; sleep 1; done
  fail "LiveKit with TURN did not start"; docker logs tc-livekit 2>&1 | tail -5
}

start_peer() {   # name, network, address [port]
  docker run -d --name "$1" --network "$2" --ip "$3" meety-turn-probe -listen ":${4:-9999}" >/dev/null
}

probe() {   # network, client address, server address, probe arguments...
  local network="$1" client="$2" server="$3"
  shift 3
  docker run --rm --network "$network" --ip "$client" meety-turn-probe \
    -server "$server:3478" -key "$key" -secret "$secret" "$@" 2>&1
}

received() { docker logs "$1" 2>&1 | grep -c '^received' || true; }
expect_count() {   # description, container, expected number of relayed datagrams received
  local got
  got="$(received "$2")"
  if [ "$got" = "$3" ]; then ok "$1"; else fail "$1 (received $got, expected $3)"; fi
}

run_generator() {
  printf '== hardened TURN generator (set-turn-scope.sh)\n'
  python3 "$root/ci/turn-scope-test.py" || failed=1
}

run_scope() {
  docker build -q -t meety-turn-probe "$root/ci/turn-probe" >/dev/null
  # A range LiveKit treats as public (TEST-NET-3), and a private one.
  docker network create --subnet 203.0.113.0/24 meety-turncheck-public >/dev/null
  docker network create --subnet 10.99.0.0/24 meety-turncheck-private >/dev/null
  local net=meety-turncheck-public lk=203.0.113.10 out

  printf '== standard TURN (compose default): LiveKit built-in rules; shows the exposure\n'
  render_livekit_config standard "$lk"
  start_livekit "$net" "$lk"
  start_peer tc-peer1 "$net" 203.0.113.20
  start_peer tc-peer2 "$net" 203.0.113.21
  out="$(probe "$net" 203.0.113.30 "$lk" -participant PA_standard -ttl 3 -peers "203.0.113.20:9999,$lk:9999,10.0.0.5:9999" -wait 6 -later 203.0.113.21:9999)"
  sleep 1
  expect_count "standard: a third-party public peer receives relayed datagrams" tc-peer1 1
  expect_count "standard: after the credentials expired, a new third-party peer still receives" tc-peer2 1
  expect_line "standard: private peer refused (LiveKit built-in)" "write 10.0.0.5:9999: permission refused" "$out"
  expect_count "standard: LiveKit's own address, non-media port: not delivered (built-in)" tc-local 0
  out="$(probe "$net" 203.0.113.30 "$lk" -participant PA_expired -ttl -10)"
  expect_line "standard: expired credentials cannot allocate" "allocation 1: refused" "$out"
  out="$(probe "$net" 203.0.113.30 "$lk" -participant PA_quota -allocations 13)"
  expect_line "standard: 12 allocations per participant" "allocation 12: ok" "$out"
  expect_line "standard: 13th allocation refused" "allocation 13: refused" "$out"

  printf '== hardened TURN: relays only to LiveKit\n'
  render_livekit_config hardened "$lk"
  start_livekit "$net" "$lk"
  start_peer tc-peer1 "$net" 203.0.113.20
  start_peer tc-peer2 "$net" 203.0.113.21
  out="$(probe "$net" 203.0.113.30 "$lk" -peers "203.0.113.20:9999,$lk:7882,$lk:9999,10.0.0.5:9999")"
  expect_line "hardened: third-party public peer refused" "write 203.0.113.20:9999: permission refused" "$out"
  expect_line "hardened: LiveKit's own address permitted (media port)" "write $lk:7882: sent" "$out"
  expect_line "hardened: private peer refused" "write 10.0.0.5:9999: permission refused" "$out"
  expect_count "hardened: nothing delivered to the third-party peer" tc-peer1 0
  expect_count "hardened: LiveKit's own address, non-media port: not delivered" tc-local 0
  out="$(probe "$net" 203.0.113.30 "$lk" -participant PA_lingering -ttl 3 -wait 6 -later 203.0.113.21:9999)"
  expect_line "hardened: after expiry, new permissions still limited to LiveKit" "write 203.0.113.21:9999: permission refused" "$out"
  expect_count "hardened: nothing delivered after expiry" tc-peer2 0

  printf '== hardened TURN with a stale address (set for .11; the server now has .10)\n'
  render_livekit_config hardened 203.0.113.11
  start_livekit "$net" "$lk"
  start_peer tc-stale "$net" 203.0.113.11
  docker run -d --name tc-stale-media --network container:tc-stale meety-turn-probe -listen :7882 >/dev/null
  out="$(probe "$net" 203.0.113.30 "$lk" -participant PA_stale -peers "$lk:7882,203.0.113.11:7882,203.0.113.11:9999,203.0.113.20:9999")"
  sleep 1
  expect_line "stale: the server's new address refused (TURN fails closed for media)" "write $lk:7882: permission refused" "$out"
  expect_line "stale: other addresses still refused" "write 203.0.113.20:9999: permission refused" "$out"
  expect_count "stale: the old address, non-media port: not delivered" tc-stale 0
  expect_count "stale: the old address, LiveKit's media port: delivered (residual until the scope is renewed)" tc-stale-media 1

  printf '== Kubernetes example with the lines of set-turn-scope.sh --print, as doc/deployment.md describes\n'
  "$compose_dir/set-turn-scope.sh" --print "$lk" > "$work/print"
  python3 - "$root/deploy/kubernetes/overlays/example/livekit.yaml.example" "$work/print" "$key" "$secret" > "$work/livekit.yaml" <<'PY2'
import sys
example, printed, key, secret = open(sys.argv[1]).read(), open(sys.argv[2]).read().splitlines(), sys.argv[3], sys.argv[4]
values = {l.strip().split(": ", 1)[0]: l.strip().split(": ", 1)[1] for l in printed if l.startswith("  ")}
out, section = [], None
for line in example.splitlines():
    if line and not line.startswith(" ") and not line.startswith("#"):
        section = line.rstrip(":")
    stripped = line.strip()
    if stripped.startswith("APIchangeme:"):
        line = f'  "{key}": "{secret}"'
    elif section == "rtc" and stripped.startswith(("use_external_ip:", "# node_ip:")):
        continue
    elif section == "turn" and stripped.startswith("enabled:"):
        line = "  enabled: true"
    out.append(line)
    if section == "rtc" and stripped.startswith("udp_port:"):
        out += [f"  node_ip: {values['node_ip']}", f"  use_external_ip: {values['use_external_ip']}"]
    if section == "turn" and stripped.startswith("external_tls:"):
        out += [f"  deny_peer_cidrs: {values['deny_peer_cidrs']}", f"  allow_restricted_peer_cidrs: {values['allow_restricted_peer_cidrs']}"]
print("\n".join(out))
PY2
  start_livekit "$net" "$lk"
  start_peer tc-peer1 "$net" 203.0.113.20
  out="$(probe "$net" 203.0.113.30 "$lk" -participant PA_kubernetes -peers "203.0.113.20:9999,$lk:7882")"
  expect_line "Kubernetes: third-party public peer refused" "write 203.0.113.20:9999: permission refused" "$out"
  expect_line "Kubernetes: LiveKit's own address permitted" "write $lk:7882: sent" "$out"

  printf '== LAN-only server (private media address)\n'
  net=meety-turncheck-private lk=10.99.0.10
  render_livekit_config standard "$lk"
  start_livekit "$net" "$lk"
  out="$(probe "$net" 10.99.0.30 "$lk" -participant PA_lan_standard -peers "$lk:7882")"
  expect_line "standard on a LAN: LiveKit's private address refused (TURN cannot reach LiveKit)" "write $lk:7882: permission refused" "$out"
  render_livekit_config hardened "$lk"
  start_livekit "$net" "$lk"
  out="$(probe "$net" 10.99.0.30 "$lk" -participant PA_lan_hardened -peers "$lk:7882,10.99.0.20:9999")"
  expect_line "hardened on a LAN: LiveKit's private address permitted" "write $lk:7882: sent" "$out"
  expect_line "hardened on a LAN: other private peer refused" "write 10.99.0.20:9999: permission refused" "$out"

  printf '== discovery against the STUN of LiveKit (set-turn-scope.sh --discover in a container at .40)\n'
  net=meety-turncheck-public lk=203.0.113.10
  render_livekit_config standard "$lk"
  start_livekit "$net" "$lk"
  mkdir -p "$work/discover" && cp "$compose_dir/set-turn-scope.sh" "$work/discover/"
  printf 'MEETY_RTC_USE_EXTERNAL_IP=true\nMEETY_RTC_NODE_IP=\n' > "$work/discover/.env"
  out="$(docker run --rm --network "$net" --ip 203.0.113.40 -v "$work/discover:/w" -e MEETY_TURN_STUN_SERVERS="$lk:3478" \
    python:3.15.2-alpine3.24 sh -c 'apk add -q --no-cache bash >/dev/null && bash /w/set-turn-scope.sh --discover && cat /w/.env' 2>&1)"
  expect_line "discovery: the address STUN reports is written" "^MEETY_RTC_NODE_IP=203.0.113.40$" "$out"
  expect_line "discovery: LiveKit's own discovery switched off" "^MEETY_RTC_USE_EXTERNAL_IP=false$" "$out"
  remove_scope_setup
}

relay_stack() {   # compose for the local-traefik stack used by the relay check
  docker compose --project-directory "$compose_dir" --env-file "$work/relay.env" -p meety-turncheck \
    -f "$compose_dir/compose.yaml" -f "$compose_dir/compose.build.yaml" "$@"
}

relay_browsers() {   # label
  local transport
  for transport in udp tls; do
    if docker run --rm --network host --ipc host -v "$e2e_dir:$e2e_dir" -w "$e2e_dir" \
      -e MEETY_E2E_BASE_URL=https://meet.localhost -e MEETY_E2E_TURN="$transport" \
      "mcr.microsoft.com/playwright:v${playwright_version}-noble" \
      npx playwright test tests/turn-relay.spec.ts | tee "$work/relay-$transport.log"; then
      if grep -q ' flaky' "$work/relay-$transport.log"; then
        ok "$1: forced relay over TURN/$transport carries audio and video both ways (passed on retry)"
      else
        ok "$1: forced relay over TURN/$transport carries audio and video both ways"
      fi
    else
      fail "$1: forced relay over TURN/$transport"
    fi
  done
}

run_relay() {
  e2e_dir="$root/src/Meety.E2E"
  playwright_version="$(node -p "require('$e2e_dir/package.json').devDependencies['@playwright/test']")"
  (cd "$e2e_dir" && npm ci --no-audit >/dev/null)

  # Standard TURN at a public-range address of the Docker host, as on a server with a public address:
  # a test network gives the host 198.51.100.1 (its gateway; LiveKit is not attached to it), LiveKit
  # advertises it and publishes its ports, and relays reach LiveKit back through the published port.
  printf '== forced relay, standard TURN (host address 198.51.100.1)\n'
  docker network create --subnet 198.51.100.0/24 --gateway 198.51.100.1 meety-turncheck-hostaddr >/dev/null
  write_env "$work/relay.env" local-traefik 198.51.100.1 standard MEETY_RTC_BIND=0.0.0.0 MEETY_EDGE_NETWORK=meety-turncheck-edge
  relay_stack up -d --build --wait
  relay_browsers standard
  relay_stack down -v >/dev/null 2>&1
  docker network rm meety-turncheck-hostaddr >/dev/null 2>&1

  # Hardened TURN at the LAN address, as in the documented local-traefik setup (ports published on
  # all interfaces): the relay reaches LiveKit's media port through that address from inside the
  # container, as on a Docker server with a public address. Loopback does not work: LiveKit does
  # not listen on the container's loopback. MEETY_TURNCHECK_ADDRESS overrides the address.
  local address="${MEETY_TURNCHECK_ADDRESS:-$("$compose_dir/set-local-ip.sh" --print)}"
  printf '== forced relay, hardened TURN (LAN address %s)\n' "$address"
  write_env "$work/relay.env" local-traefik "$address" hardened MEETY_RTC_BIND=0.0.0.0 MEETY_EDGE_NETWORK=meety-turncheck-edge
  relay_stack up -d --build --wait
  relay_browsers hardened
}

remove_scope_setup() {
  docker rm -f tc-livekit tc-peer1 tc-peer2 tc-local tc-stale tc-stale-media >/dev/null 2>&1 || true
  docker network rm meety-turncheck-public meety-turncheck-private meety-turncheck-hostaddr >/dev/null 2>&1 || true
}

# shellcheck disable=SC2317  # called by the trap
cleanup() {
  remove_scope_setup
  if [ -f "$work/relay.env" ] && [ "${MEETY_TURNCHECK_KEEP_STACK:-}" != "1" ]; then relay_stack down -v >/dev/null 2>&1 || true; fi
  rm -rf "$work"
}
trap cleanup EXIT

case "$mode" in
  generator) run_generator ;;
  scope) run_scope ;;
  relay) run_relay ;;
  all) run_generator; run_scope; run_relay ;;
  *) echo "usage: ci/turn-check.sh [generator|scope|relay|all]" >&2; exit 2 ;;
esac
exit "$failed"
