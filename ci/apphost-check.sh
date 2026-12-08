#!/usr/bin/env bash
# Development stack smoke check (Aspire AppHost): starts the stack in the background as a
# contributor would, checks it from the outside, stops it and checks that nothing is left behind.
# Run it after changing src/Meety.AppHost or upgrading Aspire. Needs Docker, the .NET SDK and
# Node.js; not part of CI (CI only builds the AppHost). The ports of the development stack (5173,
# 8080, 7880-7882, 17300-17302) must be free: stop a Compose stack on them first.
#
# Usage: ci/apphost-check.sh
#   MEETY_APPHOST_CHECK_BROWSER=1   also run the two-person meeting test (audio and video) with
#                                   Playwright's locally installed Chromium (npx playwright install)
set -euo pipefail

root="$(cd "$(dirname "${BASH_SOURCE[0]}")/.." && pwd)"
cd "$root"
version="$(sed -nE 's/.*"Aspire.Hosting.AppHost" Version="([^"]+)".*/\1/p' src/Directory.Packages.props)"
web=http://127.0.0.1:5173
server=http://127.0.0.1:8080
jar="$(mktemp)"
status=0

export ASPIRE_CLI_TELEMETRY_OPTOUT=true DOTNET_CLI_TELEMETRY_OPTOUT=1 DOTNET_NOLOGO=1
# The Aspire CLI of the AppHost's version, without installing it (dnx caches it).
aspire() { dotnet dnx --yes "aspire.cli@$version" -- "$@" --nologo --non-interactive; }
code() { curl -s -o /dev/null -w '%{http_code}' -c "$jar" -b "$jar" "$@"; }
expect() { if [ "$2" = "$3" ]; then echo "ok    $1 ($3)"; else echo "FAIL  $1: expected $2, got $3"; status=1; fi; }
until_code() { # until_code <expected> <seconds> <curl arguments...>
  local want="$1" seconds="$2" got=""; shift 2
  for _ in $(seq 1 "$((seconds * 2))"); do got="$(code "$@")"; [ "$got" = "$want" ] && break; sleep 0.5; done
  printf '%s' "$got"
}

stop_stack() { aspire stop >/dev/null 2>&1 || true; rm -f "$jar"; }
trap stop_stack EXIT

printf '== start (Aspire %s)\n' "$version"
aspire start
aspire wait web --status healthy --timeout 300

printf '\n== the stack as the browser sees it\n'
expect "web page from Vite" 200 "$(code "$web/")"
expect "server ready (LiveKit reachable)" 200 "$(code "$server/health/ready")"
expect "name saved through Vite" 200 "$(code -X PUT -H "Origin: $web" -H 'Content-Type: application/json' -d '{"displayName":"Stack check"}' "$web/api/identity")"
created="$(curl -s -c "$jar" -b "$jar" -X POST -H "Origin: $web" "$web/api/conferences" || true)"
key="$(printf '%s' "$created" | sed -nE 's/.*"key":"([^"]+)".*/\1/p')"
expect "meeting started through Vite" 22 "${#key}"
expect "join token issued" 200 "$(code -X POST -H "Origin: $web" "$web/api/conferences/$key/join")"
expect "another origin refused" 403 "$(code -X POST -H 'Origin: http://localhost:5173' "$web/api/conferences")"

printf '\n== LiveKit stops and comes back; the server recovers on its own\n'
aspire resource livekit stop >/dev/null
expect "server not ready without LiveKit" 503 "$(until_code 503 30 "$server/health/ready")"
expect "server still alive" 200 "$(code "$server/health/live")"
aspire resource livekit start >/dev/null
aspire wait livekit --status healthy --timeout 120 >/dev/null
expect "server ready again" 200 "$(until_code 200 30 "$server/health/ready")"

printf '\n== server restart while the rest keeps running\n'
aspire resource server restart >/dev/null
aspire wait server --status healthy --timeout 180 >/dev/null
expect "API through Vite after the restart" 200 "$(until_code 200 30 -H "Origin: $web" "$web/api/features")"

printf '\n== telemetry reaches the dashboard, without keys\n'
spans="$(aspire otel spans server --format Json 2>/dev/null || true)"
if printf '%s' "$spans" | grep -q '/api/conferences/{key}/join'; then echo "ok    request spans with route templates"; else echo "FAIL  no request span for /api/conferences/{key}/join"; status=1; fi
if printf '%s' "$spans" | grep -qF "$key"; then echo "FAIL  a span holds the invitation key"; status=1; else echo "ok    no invitation key in spans"; fi

if [ "${MEETY_APPHOST_CHECK_BROWSER:-}" = "1" ]; then
  printf '\n== two people exchange audio and video (local Chromium)\n'
  (cd src/Meety.E2E && npm ci --no-audit >/dev/null && MEETY_E2E_BASE_URL="$web" \
    npx playwright test tests/meeting.spec.ts -g "S07/S08" --reporter=line --output "$(mktemp -d)") || status=1
fi

printf '\n== stop; nothing is left behind\n'
aspire stop >/dev/null
left=""
for _ in $(seq 1 60); do
  left="$(docker ps -aq --filter 'name=^livekit-')"
  [ -z "$left" ] && [ "$(code "$web/")" = 000 ] && [ "$(code "$server/health/live")" = 000 ] && break
  sleep 1
done
expect "LiveKit container removed" "" "$left"
expect "Vite stopped" 000 "$(code "$web/")"
expect "server stopped" 000 "$(code "$server/health/live")"

exit "$status"
