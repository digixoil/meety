#!/usr/bin/env bash
# Checks a running Meety stack from the host it runs on: containers, DNS, certificates, readiness,
# version, security headers, signaling, the media address LiveKit advertises, media ports, TURN
# security (off, standard or hardened, and whether hardened matches the address) and an
# API flow (name, start, join, cross-site refusal). Reads the addresses from .env; never prints
# secrets. Prints PASS/FAIL/WARN/SKIP per check; exit code 0 only without FAIL.
#
# Usage (in deploy/compose, after `docker compose up -d --wait`):
#   ./verify.sh
# Not covered (needs other networks and real devices): doc/manual-testing.md.
set -uo pipefail

cd "$(dirname "${BASH_SOURCE[0]}")" || exit 2
[ -f .env ] || { echo "no .env next to compose.yaml: copy a preset first (doc/deployment.md)"; exit 2; }

fails=0
warns=0
pass() { printf 'PASS  %s\n' "$1"; }
fail() { printf 'FAIL  %s\n' "$1"; fails=$((fails + 1)); }
warn() { printf 'WARN  %s\n' "$1"; warns=$((warns + 1)); }
skip() { printf 'SKIP  %s\n' "$1"; }
check() { if [ "$1" = "$2" ]; then pass "$3"; else fail "$4"; fi; }
env_value() { grep -E "^$1=" .env 2>/dev/null | tail -1 | cut -d= -f2- | sed -E 's/^"(.*)"$/\1/'; }

base="$(env_value MEETY_PUBLIC_BASE_URL)"
signaling="$(env_value MEETY_LIVEKIT_PUBLIC_URL)"
turn="$(env_value MEETY_TURN_HOST)"
turn_enabled="$(env_value MEETY_TURN_ENABLED)"
if [ -z "$base" ] || [ -z "$signaling" ]; then echo "MEETY_PUBLIC_BASE_URL and MEETY_LIVEKIT_PUBLIC_URL must be set in .env"; exit 2; fi
meet="$(printf '%s' "$base" | sed -E 's#^[a-z]+://([^/:]+).*#\1#')"
rtc="$(printf '%s' "$signaling" | sed -E 's#^[a-z]+://([^/:]+).*#\1#')"
rtc_http="$(printf '%s' "$signaling" | sed -E 's#^wss://#https://#; s#^ws://#http://#')"
public=false
case "$base" in https://*) public=true ;; esac
# *.localhost uses Traefik's self-signed certificate: accept it, but say so.
curl_opts=(-s -m 10)
case "$meet" in *.localhost) curl_opts+=(-k) ;; esac
get() { curl "${curl_opts[@]}" "$@"; }

echo "== containers"
for service in app livekit; do
  state="$(docker compose ps --format '{{.Service}} {{.Health}}' 2>/dev/null | awk -v s="$service" '$1==s {print $2}')"
  check "$state" healthy "$service healthy" "$service not healthy (${state:-not running})"
done

echo "== DNS"
declare -A address
names=("$meet")
[ "$rtc" != "$meet" ] && names+=("$rtc")
[ "$public" = true ] && [ "$turn_enabled" = true ] && [ -n "$turn" ] && names+=("$turn")
for name in "${names[@]}"; do
  address[$name]="$(getent ahostsv4 "$name" | awk 'NR==1 {print $1}')"
  if [ -n "${address[$name]}" ]; then
    pass "$name -> ${address[$name]}"
  elif [[ "$name" == localhost || "$name" == *.localhost ]]; then
    # Browsers and curl resolve *.localhost to loopback themselves (RFC 6761); the system may not.
    address[$name]=127.0.0.1
    pass "$name -> 127.0.0.1 (loopback by definition)"
  else
    fail "$name does not resolve"
  fi
done
if [ "${#names[@]}" -gt 1 ]; then
  distinct="$(for name in "${names[@]}"; do printf '%s\n' "${address[$name]}"; done | sort -u | wc -l)"
  if [ "$distinct" -eq 1 ]; then pass "all names resolve to the same address"; else warn "the names resolve to different addresses (usually they all point to this host)"; fi
fi

echo "== certificates"
if [ "$public" != true ]; then
  skip "plain HTTP: no certificates"
else
  for name in "${names[@]}"; do
    verify="$(openssl s_client -connect "${address[$name]:-$name}:443" -servername "$name" </dev/null 2>/dev/null | awk -F': ' '/Verify return code/ {print $2; exit}')"
    case "$verify" in
      "0 (ok)") pass "$name: certificate valid" ;;
      "") fail "$name:443: no TLS answer" ;;
      *) case "$name" in
           *.localhost) warn "$name: self-signed certificate (expected for *.localhost)" ;;
           *) fail "$name: certificate not valid ($verify)" ;;
         esac ;;
    esac
  done
fi

echo "== web app and signaling"
# Traefik adds a route only once the container reports healthy: right after `up --wait` it can
# still answer 404 for a few seconds.
for _ in $(seq 1 30); do
  ready="$(get -o /dev/null -w '%{http_code}' "$base/health/ready")"
  [ "$ready" = 404 ] || [ "$ready" = 000 ] || break
  sleep 1
done
check "$ready" 200 "$base/health/ready 200 (LiveKit reachable, credentials accepted)" "$base/health/ready answered $ready"
identity="$(get -f "$base/system/component-identity")"
if [ -n "$identity" ]; then
  pass "version: $(printf '%s' "$identity" | sed -E 's/.*"version":"([^"]*)".*"commit":("?[^",}]*"?).*/\1 (commit \2)/')"
else
  fail "component identity not reachable"
fi
headers="$(get -I "$base/")"
if [ "$public" = true ]; then
  if printf '%s' "$headers" | grep -qi '^strict-transport-security: max-age='; then pass "HSTS sent"; else fail "HSTS missing on $base/"; fi
else
  skip "HSTS (plain HTTP)"
fi
if printf '%s' "$headers" | grep -qi "^content-security-policy:.*$signaling"; then pass "CSP allows only this site and $signaling"; else fail "CSP missing or without $signaling"; fi
rtc_ok="$(get "$rtc_http/")"
check "$rtc_ok" OK "$rtc_http/ answers OK (signaling)" "$rtc_http/ answered '${rtc_ok:0:40}'"

if [ "$public" = true ]; then
  twirp="$(get -o /dev/null -w '%{http_code}' -X POST -H 'Content-Type: application/json' -d '{}' "$rtc_http/twirp/livekit.RoomService/ListRooms")"
  case "$twirp" in
    404) pass "LiveKit management API not reachable through $rtc" ;;
    401|403) warn "LiveKit management API (/twirp) reachable through $rtc (it still needs the API secret; exclude the path in the router, as deploy/compose/compose.yaml does)" ;;
    *) warn "LiveKit management API through $rtc answered $twirp (expected 404)" ;;
  esac
fi

echo "== proxy trust"
trusted="$(env_value MEETY_TRUSTED_PROXY_NETWORK)"; trusted="${trusted:-172.16.0.0/12}"
if [ "$(env_value MEETY_TRAEFIK_ENABLE)" != true ]; then
  skip "trusted proxy network (no Traefik in front of this stack)"
else
  edge="$(env_value MEETY_EDGE_NETWORK)"; edge="${edge:-meety-edge}"
  subnets="$(docker network inspect "$edge" -f '{{range .IPAM.Config}}{{.Subnet}} {{end}}' 2>/dev/null | xargs)"
  if [ -z "$subnets" ]; then
    warn "network $edge not found: cannot compare MEETY_TRUSTED_PROXY_NETWORK=$trusted with it"
  elif [[ " $subnets " == *" $trusted "* ]]; then
    pass "forwarded client addresses trusted only from the proxy network $edge ($trusted)"
  else
    warn "MEETY_TRUSTED_PROXY_NETWORK=$trusted is not the proxy network $edge ($subnets): any container in that range can fake client addresses and dodge rate limits; set it to ${subnets%% *}"
  fi
fi

echo "== LiveKit media address and ports"
node_ip="$(docker compose logs livekit 2>/dev/null | grep -o '"nodeIP":"[^"]*"' | tail -1 | cut -d'"' -f4)"
private='^(10\.|172\.(1[6-9]|2[0-9]|3[01])\.|192\.168\.|127\.)'
if [ -z "$node_ip" ]; then
  fail "LiveKit start-up line with nodeIP not found in the logs"
elif [[ "$node_ip" =~ ^127\. ]] && [ "$public" != true ]; then
  warn "LiveKit advertises $node_ip: only a browser on the Docker host network can send media (run ./set-local-ip.sh)"
elif [[ "$node_ip" =~ $private ]]; then
  if [ "$public" = true ]; then
    warn "LiveKit advertises the private address $node_ip: only browsers in this network can send media (internet use: MEETY_RTC_USE_EXTERNAL_IP=true or MEETY_RTC_NODE_IP=<public address>)"
  else
    pass "LiveKit advertises the LAN address $node_ip"
  fi
elif [ -n "${address[$rtc]:-}" ] && [ "$node_ip" != "${address[$rtc]}" ]; then
  warn "LiveKit advertises $node_ip but $rtc resolves to ${address[$rtc]} (fine only if both reach this host)"
else
  pass "LiveKit advertises $node_ip"
fi
tcp_port="$(env_value MEETY_RTC_TCP_PORT)"; tcp_port="${tcp_port:-7881}"
udp_port="$(env_value MEETY_RTC_UDP_PORT)"; udp_port="${udp_port:-7882}"
turn_port="$(env_value MEETY_TURN_UDP_PORT)"; turn_port="${turn_port:-3478}"
specs=("tcp:$tcp_port:WebRTC over TCP" "udp:$udp_port:WebRTC media")
[ "$turn_enabled" = true ] && specs+=("udp:$turn_port:TURN over UDP")
if listening="$(ss -Hlntu 2>/dev/null)" && [ -n "$listening" ]; then
  for spec in "${specs[@]}"; do
    IFS=: read -r proto port label <<< "$spec"
    if printf '%s\n' "$listening" | awk -v p="$proto" -v n=":$port" '$1==p && $5 ~ n"$" {found=1} END {exit !found}'; then
      pass "$label: $proto $port listening"
    else
      fail "$label: nothing listens on $proto $port"
    fi
  done
else
  skip "media ports (no ss on this host; with Docker Desktop the ports live in its VM)"
fi
echo "      (router forwarding cannot be seen from here: doc/manual-testing.md)"

echo "== TURN security (doc/security.md, TURN)"
# The configuration LiveKit runs with, not .env (which may have changed since).
running="$(docker inspect "$(docker compose ps -q livekit 2>/dev/null)" --format '{{range .Config.Env}}{{println .}}{{end}}' 2>/dev/null)"
turn_running="$(printf '%s\n' "$running" | awk '/^turn:/ {t = 1; next} /^[^ ]/ {t = 0} t')"
running_value() { printf '%s\n' "$1" | sed -n "s/^ *$2: *//p" | head -1; }
deny="$(running_value "$turn_running" deny_peer_cidrs)"
allow="$(running_value "$turn_running" allow_restricted_peer_cidrs)"
external="$(printf '%s\n' "$running" | awk '/^rtc:/ {t = 1; next} /^[^ ]/ {t = 0} t' | sed -n 's/^ *use_external_ip: *//p' | head -1)"
if [ -z "$running" ]; then
  skip "TURN security (LiveKit container not found)"
elif [ "$(running_value "$turn_running" enabled)" != true ]; then
  pass "TURN off"
elif { [ -z "$deny" ] || [ "$deny" = "[]" ]; } && [[ "$node_ip" =~ $private ]]; then
  warn "standard TURN cannot reach LiveKit at the private address $node_ip: use hardened TURN (./set-turn-scope.sh $node_ip) or turn TURN off"
elif [ -z "$deny" ] || [ "$deny" = "[]" ]; then
  warn "standard TURN: anyone in a meeting can relay UDP from this server to any public address (optional: hardened TURN with ./set-turn-scope.sh)"
elif [ "$deny" = '["0.0.0.0/0", "::/0"]' ]; then
  warn "TURN relays nothing (every peer denied)"
elif [ -n "$node_ip" ] && [ -x ./set-turn-scope.sh ] && expected="$(./set-turn-scope.sh --print "$node_ip" 2>/dev/null)" \
  && [ "$deny" = "$(running_value "$expected" deny_peer_cidrs)" ] && [ "$allow" = "$(running_value "$expected" allow_restricted_peer_cidrs)" ] \
  && [ "$external" = false ]; then
  pass "hardened TURN: relays only to LiveKit at $node_ip"
  # A public media address can change (dynamic address): compare it with what STUN reports now.
  if ! [[ "$node_ip" =~ $private ]] && current="$(./set-turn-scope.sh --print --discover 2>/dev/null)"; then
    current="$(running_value "$current" node_ip)"
    if [ "$current" != "$node_ip" ]; then
      warn "this host's public address is now $current, LiveKit still uses $node_ip: ./set-turn-scope.sh --discover --apply"
    fi
  fi
else
  fail "hardened TURN does not match the advertised address ${node_ip:-?}: ./set-turn-scope.sh <address> (or --discover) --apply"
fi
env_deny="$(env_value MEETY_TURN_DENY_PEER_CIDRS | sed -E "s/^'(.*)'$/\1/")"
if [ -n "$running" ] && [ "${env_deny:-[]}" != "${deny:-[]}" ]; then
  warn "TURN peer lists in .env differ from the running LiveKit: docker compose up -d --wait"
fi

echo "== API flow (start and join a short-lived meeting)"
jar="$(mktemp)"
trap 'rm -f "$jar"' EXIT
api() { get -c "$jar" -b "$jar" -H "Origin: $base" -H 'Content-Type: application/json' "$@"; }
status="$(api -o /dev/null -w '%{http_code}' -X PUT -d '{"displayName":"Deployment check"}' "$base/api/identity")"
check "$status" 200 "set a display name" "set a display name: $status"
code="$(env_value MEETY_CREATION_CODE)"
if [ -n "$(env_value MEETY_TEST_MEETING_KEY)" ]; then warn "MEETY_TEST_MEETING_KEY is set: a test meeting with a fixed link is on; clear it when testing is done"; fi
# Starting is limited per visitor address (10 per minute; 5 wrong codes in a quarter hour lock the
# address out of starting), and everything on this host shares one address. The start with the
# right code shows a limit without spending a wrong attempt; the wrong-code check runs last, only
# when the start was not limited.
limited() { printf '%s' "$1" | head -1 | python3 -c 'import json,sys
try: print(json.load(sys.stdin).get("title", "rate limited"))
except ValueError: print("rate limited")'; }
if [ -n "$code" ]; then
  body="$(python3 -c 'import json,sys; print(json.dumps({"creationCode": sys.argv[1]}))' "$code")"
else
  body='{}'
  if [ "$public" = true ]; then warn "no MEETY_CREATION_CODE: anyone who finds the address can start meetings"; fi
fi
created="$(api -w '\n%{http_code}' -X POST -d "$body" "$base/api/conferences")"
case "$(printf '%s' "$created" | tail -1)" in
  201)
    key="$(printf '%s' "$created" | head -1 | python3 -c 'import json,sys; print(json.load(sys.stdin)["key"])')"
    pass "start a meeting"
    joined="$(api -o /dev/null -w '%{http_code}' -X POST "$base/api/conferences/$key/join")"
    check "$joined" 200 "join it (token issued; the empty meeting ends by itself)" "join answered $joined"
    ;;
  429) warn "starting is limited for this host's address right now ($(limited "$created")); try again later" ;;
  *) fail "start a meeting answered $(printf '%s' "$created" | tail -1)" ;;
esac
if [ -n "$code" ] && [ "$(printf '%s' "$created" | tail -1)" != 429 ]; then
  denied="$(api -w '\n%{http_code}' -X POST -d '{"creationCode":"definitely-wrong"}' "$base/api/conferences")"
  case "$(printf '%s' "$denied" | tail -1)" in
    403) pass "a wrong creation code is refused (uses 1 of this address's 5 wrong attempts per quarter hour)" ;;
    429) warn "wrong-code check limited for this host's address ($(limited "$denied"))" ;;
    *) fail "a wrong creation code answered $(printf '%s' "$denied" | tail -1)" ;;
  esac
fi
foreign="$(get -o /dev/null -w '%{http_code}' -X POST -H 'Origin: https://evil.example' "$base/api/conferences")"
check "$foreign" 403 "requests from another site are refused" "a cross-site request answered $foreign"

echo
echo "== summary: $fails FAIL, $warns WARN"
[ "$fails" -eq 0 ]
