#!/usr/bin/env bash
# TURN checks against throwaway containers on private Docker networks; never against a deployment.
#
#   scope   LiveKit configured from deploy/compose/compose.yaml and set-turn-scope.sh: what its
#           embedded TURN relays to (ci/turn-probe computes TURN credentials from the test key pair
#           and writes datagrams through a relay). A control run without the scope must detect an
#           open relay, so the check cannot pass by accident.
#   relay   browsers forced onto TURN (iceTransportPolicy relay) in a real meeting on the
#           local-traefik stack built from this checkout: once over TURN/UDP, once over TURN/TLS
#           through Traefik on 443 (tests/turn-relay.spec.ts).
#
# Usage: ci/turn-check.sh [scope|relay|all]      (default: all). Needs Docker with Compose v2;
#        relay also needs Node.js, host port 443 free and a LAN address (deploy/compose/set-local-ip.sh).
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

# LiveKit's config as compose.yaml renders it for a server with TURN, the given media address and,
# unless "none", the peer lists set-turn-scope.sh prints for it.
render_livekit_config() {
  local address="$1" scope="$2" env="$work/env"
  sed -e '/^MEETY_RTC_NODE_IP=/d' -e '/^MEETY_TURN_ENABLED=/d' -e '/^MEETY_LIVEKIT_API_/d' \
    "$compose_dir/presets/local-full.env.example" > "$env"
  printf 'MEETY_RTC_NODE_IP=%s\nMEETY_TURN_ENABLED=true\nMEETY_LIVEKIT_API_KEY=%s\nMEETY_LIVEKIT_API_SECRET=%s\n' \
    "$address" "$key" "$secret" >> "$env"
  case "$scope" in
    none) ;;
    open) printf "MEETY_TURN_DENY_PEER_CIDRS='[]'\n" >> "$env" ;;
    *)
      "$compose_dir/set-turn-scope.sh" --print "$scope" > "$work/scope"
      printf "MEETY_TURN_DENY_PEER_CIDRS='%s'\n" "$(sed -n 's/^ *deny_peer_cidrs: //p' "$work/scope")" >> "$env"
      printf "MEETY_TURN_ALLOW_PEER_CIDRS='%s'\n" "$(sed -n 's/^ *allow_restricted_peer_cidrs: //p' "$work/scope")" >> "$env"
      ;;
  esac
  docker compose --project-directory "$compose_dir" -f "$compose_dir/compose.yaml" --env-file "$env" config --format json \
    | python3 -c 'import json, sys; s = json.load(sys.stdin)["services"]["livekit"]; print(s["image"]); print(s["environment"]["LIVEKIT_CONFIG"], end="")' \
    > "$work/rendered"
  livekit_image="$(head -1 "$work/rendered")"
  tail -n +2 "$work/rendered" > "$work/livekit.yaml"
}

start_livekit() {   # network, address
  docker rm -f tc-livekit tc-peer1 tc-peer2 tc-local >/dev/null 2>&1 || true
  docker run -d --name tc-livekit --network "$1" --ip "$2" --user 65532:65532 --read-only --cap-drop ALL \
    -e LIVEKIT_CONFIG="$(cat "$work/livekit.yaml")" "$livekit_image" >/dev/null
  docker run -d --name tc-local --network container:tc-livekit meety-turn-probe -listen :9999 >/dev/null
  for _ in $(seq 1 30); do docker logs tc-livekit 2>&1 | grep -q "Starting TURN server" && return; sleep 1; done
  fail "LiveKit with TURN did not start"; docker logs tc-livekit 2>&1 | tail -5
}

start_peer() { docker run -d --name "$1" --network "$2" --ip "$3" meety-turn-probe -listen :9999 >/dev/null; }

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

run_scope() {
  printf '== TURN relay scope (LiveKit from compose.yaml)\n'
  docker build -q -t meety-turn-probe "$root/ci/turn-probe" >/dev/null
  # A range LiveKit treats as public (TEST-NET-3), and a private one.
  docker network create --subnet 203.0.113.0/24 meety-turncheck-public >/dev/null
  docker network create --subnet 10.99.0.0/24 meety-turncheck-private >/dev/null
  local net=meety-turncheck-public lk=203.0.113.10 out

  render_livekit_config "$lk" "$lk"
  start_livekit "$net" "$lk"
  start_peer tc-peer1 "$net" 203.0.113.20
  start_peer tc-peer2 "$net" 203.0.113.21
  out="$(probe "$net" 203.0.113.30 "$lk" -peers "203.0.113.20:9999,$lk:7882,$lk:9999,10.0.0.5:9999")"
  expect_line "third-party public peer refused" "write 203.0.113.20:9999: permission refused" "$out"
  expect_line "LiveKit's own address permitted (media port)" "write $lk:7882: sent" "$out"
  expect_line "private peer refused" "write 10.0.0.5:9999: permission refused" "$out"
  expect_count "nothing delivered to the third-party peer" tc-peer1 0
  expect_count "LiveKit's own address, non-media port: not delivered" tc-local 0
  out="$(probe "$net" 203.0.113.30 "$lk" -participant PA_expired -ttl -10)"
  expect_line "expired credentials cannot allocate" "allocation 1: refused" "$out"
  out="$(probe "$net" 203.0.113.30 "$lk" -participant PA_lingering -ttl 3 -wait 6 -later 203.0.113.21:9999)"
  expect_line "after expiry: new permissions still limited to LiveKit" "write 203.0.113.21:9999: permission refused" "$out"
  out="$(probe "$net" 203.0.113.30 "$lk" -participant PA_quota -allocations 13)"
  expect_line "12 allocations per participant" "allocation 12: ok" "$out"
  expect_line "13th allocation refused" "allocation 13: refused" "$out"

  printf '== control: LiveKit without the scope must be detected as an open relay\n'
  render_livekit_config "$lk" open
  start_livekit "$net" "$lk"
  start_peer tc-peer1 "$net" 203.0.113.20
  start_peer tc-peer2 "$net" 203.0.113.21
  out="$(probe "$net" 203.0.113.30 "$lk" -participant PA_control -ttl 3 -peers 203.0.113.20:9999 -wait 6 -later 203.0.113.21:9999)"
  sleep 1
  expect_count "control: open relay detected (third-party peer received)" tc-peer1 1
  expect_count "control: an expired credential still opens new permissions (LiveKit behaviour)" tc-peer2 1

  printf '== compose default without set-turn-scope.sh: TURN relays to nothing\n'
  render_livekit_config "$lk" none
  start_livekit "$net" "$lk"
  out="$(probe "$net" 203.0.113.30 "$lk" -participant PA_default -peers "$lk:7882,203.0.113.20:9999")"
  expect_line "default: LiveKit's own address refused" "write $lk:7882: permission refused" "$out"
  expect_line "default: third-party peer refused" "write 203.0.113.20:9999: permission refused" "$out"

  printf '== private media address (LAN-only server)\n'
  net=meety-turncheck-private lk=10.99.0.10
  render_livekit_config "$lk" "$lk"
  start_livekit "$net" "$lk"
  out="$(probe "$net" 10.99.0.30 "$lk" -participant PA_private -peers "$lk:7882,10.99.0.20:9999")"
  expect_line "private media address permitted (allowance)" "write $lk:7882: sent" "$out"
  expect_line "other private peer refused" "write 10.99.0.20:9999: permission refused" "$out"
  remove_scope_setup
}

relay_stack() {   # compose for the local-traefik stack used by the relay check
  docker compose --project-directory "$compose_dir" --env-file "$work/relay.env" -p meety-turncheck \
    -f "$compose_dir/compose.yaml" -f "$compose_dir/compose.build.yaml" "$@"
}

run_relay() {
  printf '== forced relay in browsers (local-traefik stack built from this checkout)\n'
  local e2e_dir="$root/src/Meety.E2E" playwright_version
  playwright_version="$(node -p "require('$e2e_dir/package.json').devDependencies['@playwright/test']")"
  # The documented local-traefik setup: LiveKit advertises this machine's LAN address and publishes
  # its ports on all interfaces. The relay then reaches LiveKit's media port through that address
  # from inside the container, as on a Docker server with a public address (loopback does not work:
  # LiveKit does not listen on the container's loopback). MEETY_TURNCHECK_ADDRESS overrides.
  local address="${MEETY_TURNCHECK_ADDRESS:-$("$compose_dir/set-local-ip.sh" --print)}"
  printf 'media address %s\n' "$address"
  "$compose_dir/set-turn-scope.sh" --print "$address" > "$work/scope"
  sed -e '/^MEETY_RTC_NODE_IP=/d' -e '/^MEETY_RTC_BIND=/d' -e '/^MEETY_TURN_ENABLED=/d' \
    "$compose_dir/presets/local-traefik.env.example" > "$work/relay.env"
  {
    printf 'MEETY_RTC_NODE_IP=%s\nMEETY_RTC_BIND=0.0.0.0\nMEETY_TURN_ENABLED=true\n' "$address"
    printf "MEETY_TURN_DENY_PEER_CIDRS='%s'\n" "$(sed -n 's/^ *deny_peer_cidrs: //p' "$work/scope")"
    printf "MEETY_TURN_ALLOW_PEER_CIDRS='%s'\n" "$(sed -n 's/^ *allow_restricted_peer_cidrs: //p' "$work/scope")"
    printf 'MEETY_EDGE_NETWORK=meety-turncheck-edge\n'
  } >> "$work/relay.env"
  (cd "$e2e_dir" && npm ci --no-audit >/dev/null)
  relay_stack up -d --build --wait
  for transport in udp tls; do
    if docker run --rm --network host --ipc host -v "$e2e_dir:$e2e_dir" -w "$e2e_dir" \
      -e MEETY_E2E_BASE_URL=https://meet.localhost -e MEETY_E2E_TURN="$transport" \
      "mcr.microsoft.com/playwright:v${playwright_version}-noble" \
      npx playwright test tests/turn-relay.spec.ts | tee "$work/relay-$transport.log"; then
      if grep -q ' flaky' "$work/relay-$transport.log"; then
        ok "forced relay over TURN/$transport carries audio and video both ways (passed on retry)"
      else
        ok "forced relay over TURN/$transport carries audio and video both ways"
      fi
    else
      fail "forced relay over TURN/$transport"
    fi
  done
}

remove_scope_setup() {
  docker rm -f tc-livekit tc-peer1 tc-peer2 tc-local >/dev/null 2>&1 || true
  docker network rm meety-turncheck-public meety-turncheck-private >/dev/null 2>&1 || true
}

# shellcheck disable=SC2317  # called by the trap
cleanup() {
  remove_scope_setup
  if [ -f "$work/relay.env" ] && [ "${MEETY_TURNCHECK_KEEP_STACK:-}" != "1" ]; then relay_stack down -v >/dev/null 2>&1 || true; fi
  rm -rf "$work"
}
trap cleanup EXIT

case "$mode" in
  scope) run_scope ;;
  relay) run_relay ;;
  all) run_scope; run_relay ;;
  *) echo "usage: ci/turn-check.sh [scope|relay|all]" >&2; exit 2 ;;
esac
exit "$failed"
