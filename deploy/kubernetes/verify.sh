#!/usr/bin/env bash
# Checks a Meety deployment from outside, by its public names only (no cluster or host access):
# DNS, certificates, readiness, version, security headers, signaling through the ingress, the
# LiveKit management API not exposed, an API flow up to a LiveKit-accepted join token, a
# cross-site refusal and, when a TURN name is given, TURN over TLS (a STUN Binding request).
# Works for any deployment shape (Kubernetes, Compose, behind an edge proxy). Never prints secrets.
#
# Usage: deploy/kubernetes/verify.sh <meet-name> <rtc-name> [turn-name]
#   MEETY_CREATION_CODE=...   the instance's creation code, if it has one (read, never printed);
#                             each run then uses 1 of the 5 wrong-code attempts per quarter hour
#                             of the address it runs from
# Not covered (needs other networks, real devices or two public addresses): media ports, calls,
# separate rate limits per visitor; see the README "Check the deployment".
set -uo pipefail

meet="${1:-}"; rtc="${2:-}"; turn="${3:-}"
if [ -z "$meet" ] || [ -z "$rtc" ]; then
  echo "usage: $0 <meet-name> <rtc-name> [turn-name]   (for example meet.example.com rtc.example.com turn.example.com)" >&2
  exit 2
fi
for tool in curl openssl python3 getent; do
  command -v "$tool" >/dev/null || { echo "needs $tool" >&2; exit 2; }
done

fails=0
warns=0
pass() { printf 'PASS  %s\n' "$1"; }
fail() { printf 'FAIL  %s\n' "$1"; fails=$((fails + 1)); }
warn() { printf 'WARN  %s\n' "$1"; warns=$((warns + 1)); }
names=("$meet" "$rtc"); [ -n "$turn" ] && names+=("$turn")

echo "== DNS"
addresses=()
for name in "${names[@]}"; do
  address="$(getent ahostsv4 "$name" | awk 'NR==1 {print $1}')"
  [ -n "$address" ] && pass "$name -> $address" || fail "$name does not resolve"
  addresses+=("$address")
done
if [ "$(printf '%s\n' "${addresses[@]}" | grep . | sort -u | wc -l)" -gt 1 ]; then
  echo "INFO  the names resolve to different addresses (fine for split DNS; client addresses in tests may differ)"
fi

echo "== certificates"
for name in "${names[@]}"; do
  verify="$(openssl s_client -connect "$name:443" -servername "$name" </dev/null 2>/dev/null | awk -F': ' '/Verify return code/ {print $2; exit}')"
  case "$verify" in
    "0 (ok)") pass "$name: certificate valid" ;;
    "") fail "$name:443: no TLS answer" ;;
    *) fail "$name: certificate not valid ($verify)" ;;
  esac
done

echo "== web app"
ready="$(curl -s -o /dev/null -w '%{http_code}' "https://$meet/health/ready")"
[ "$ready" = 200 ] && pass "ready (LiveKit reachable from the app, credentials accepted)" || fail "https://$meet/health/ready answered $ready"
identity="$(curl -fsS "https://$meet/system/component-identity" 2>/dev/null)"
[ -n "$identity" ] && pass "version: $(printf '%s' "$identity" | python3 -c 'import json,sys; d=json.load(sys.stdin); print(d.get("version"), "(commit " + str(d.get("commit")) + ")")')" || fail "component identity not reachable"
headers="$(curl -sI "https://$meet/")"
printf '%s' "$headers" | grep -qi '^strict-transport-security: max-age=31536000' && pass "HSTS sent" || fail "HSTS missing"
printf '%s' "$headers" | grep -qi '^content-security-policy:.*wss://'"$rtc" && pass "CSP allows wss://$rtc" || fail "CSP missing or without wss://$rtc"

echo "== signaling"
validate="$(curl -s -o /dev/null -w '%{http_code}' "https://$rtc/rtc/validate")"
[ "$validate" = 401 ] && pass "https://$rtc/rtc reaches LiveKit (401 without a token)" || fail "https://$rtc/rtc/validate answered $validate (expected 401 from LiveKit)"
twirp="$(curl -s -o /dev/null -w '%{http_code}' -X POST -H 'Content-Type: application/json' -d '{}' "https://$rtc/twirp/livekit.RoomService/ListRooms")"
[ "$twirp" = 404 ] && pass "LiveKit management API not reachable through $rtc" || fail "LiveKit management API through $rtc answered $twirp (expected 404)"

echo "== API flow (a short-lived meeting; it ends by itself)"
jar="$(mktemp)"
trap 'rm -f "$jar"' EXIT
api() { curl -s -c "$jar" -b "$jar" -H "Origin: https://$meet" -H 'Content-Type: application/json' "$@"; }
status="$(api -o /dev/null -w '%{http_code}' -X PUT -d '{"displayName":"Deployment check"}' "https://$meet/api/identity")"
[ "$status" = 200 ] && pass "set a display name" || fail "set a display name: $status"
# Starting meetings is limited per visitor address (10 per minute; 5 wrong codes in a quarter
# hour lock the address out of starting). Everything behind one address shares these budgets, for
# example every process on the server itself. The start with the right code shows a limit without
# spending a wrong attempt; the wrong-code check runs last and only when the start was not limited.
limited() { printf '%s' "$1" | head -1 | python3 -c 'import json,sys
try: print(json.load(sys.stdin).get("title", "rate limited"))
except ValueError: print("rate limited")'; }
if [ -n "${MEETY_CREATION_CODE:-}" ]; then
  body="$(python3 -c 'import json,os; print(json.dumps({"creationCode": os.environ["MEETY_CREATION_CODE"]}))')"
else
  body='{}'
fi
created="$(api -w '\n%{http_code}' -X POST -d "$body" "https://$meet/api/conferences")"
case "$(printf '%s' "$created" | tail -1)" in
  201)
    pass "start a meeting"
    key="$(printf '%s' "$created" | head -1 | python3 -c 'import json,sys; print(json.load(sys.stdin)["key"])')"
    joined="$(api -w '\n%{http_code}' -X POST "https://$meet/api/conferences/$key/join")"
    if [ "$(printf '%s' "$joined" | tail -1)" = 200 ]; then
      token="$(printf '%s' "$joined" | head -1 | python3 -c 'import json,sys; print(json.load(sys.stdin)["accessToken"])')"
      accepted="$(curl -s -o /dev/null -w '%{http_code}' "https://$rtc/rtc/validate?access_token=$token")"
      [ "$accepted" = 200 ] && pass "join it; LiveKit accepts the token through $rtc" || fail "LiveKit answered $accepted to the join token"
    else
      fail "join answered $(printf '%s' "$joined" | tail -1)"
    fi
    ;;
  403) if [ -z "${MEETY_CREATION_CODE:-}" ]; then warn "starting needs a creation code: set MEETY_CREATION_CODE to check the rest of the flow"; else fail "the creation code was refused"; fi ;;
  429) warn "starting is limited for this address right now ($(limited "$created")); try again later" ;;
  *) fail "start a meeting answered $(printf '%s' "$created" | tail -1)" ;;
esac
if [ -n "${MEETY_CREATION_CODE:-}" ] && [ "$(printf '%s' "$created" | tail -1)" != 429 ]; then
  denied="$(api -w '\n%{http_code}' -X POST -d '{"creationCode":"definitely-wrong"}' "https://$meet/api/conferences")"
  case "$(printf '%s' "$denied" | tail -1)" in
    403) pass "a wrong creation code is refused (uses 1 of this address's wrong attempts per quarter hour)" ;;
    429) warn "wrong-code check limited for this address ($(limited "$denied"))" ;;
    *) fail "a wrong creation code answered $(printf '%s' "$denied" | tail -1)" ;;
  esac
fi
foreign="$(curl -s -o /dev/null -w '%{http_code}' -X POST -H 'Origin: https://evil.example' "https://$meet/api/conferences")"
[ "$foreign" = 403 ] && pass "requests from another site are refused" || fail "a cross-site request answered $foreign"

if [ -n "$turn" ]; then
  echo "== TURN over TLS"
  # A STUN Binding request over TLS on 443: LiveKit's TURN server answers with Binding Success.
  if python3 - "$turn" <<'PY'
import os, socket, ssl, struct, sys
host = sys.argv[1]
txid = os.urandom(12)
request = struct.pack("!HHI", 0x0001, 0, 0x2112A442) + txid
with socket.create_connection((host, 443), timeout=10) as raw:
    with ssl.create_default_context().wrap_socket(raw, server_hostname=host) as tls:
        tls.sendall(request)
        answer = tls.recv(512)
sys.exit(0 if len(answer) >= 20 and answer[:2] == b"\x01\x01" and answer[8:20] == txid else 1)
PY
  then pass "$turn:443 answers STUN over TLS (TURN relay reachable)"; else fail "$turn:443: no STUN answer over TLS"; fi
fi

echo
echo "== summary: $fails FAIL, $warns WARN"
[ "$fails" -eq 0 ]
