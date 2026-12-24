#!/usr/bin/env bash
# End-to-end tests: builds and starts the local-full Compose stack, runs Playwright in its official
# container (browsers and their system libraries included) on the host network, then stops the
# stack. Needs Docker with Compose v2 and Node.js (for npm ci of the test project).
#
# Usage: ci/e2e.sh [playwright arguments...]      for example: ci/e2e.sh -g S07
#   MEETY_E2E_KEEP_STACK=1   leave the stack running afterwards
set -euo pipefail

root="$(cd "$(dirname "${BASH_SOURCE[0]}")/.." && pwd)"
compose_dir="$root/deploy/compose"
e2e_dir="$root/src/Meety.E2E"
playwright_version="$(node -p "require('$e2e_dir/package.json').devDependencies['@playwright/test']")"
project="meety-e2e"

# The browsers run in a container on the Docker host network, where loopback reaches the published
# media ports; a browser on the host OS needs the LAN address instead (deploy/compose/set-local-ip.sh).
export MEETY_RTC_NODE_IP=127.0.0.1 MEETY_RTC_BIND=127.0.0.1
# Short room timeouts and a 3-person cap make lifecycle, three-way calls and the full-meeting refusal
# observable in tests; the whole browser container shares one address, so the per-address rate
# limits are raised.
export MEETY_ROOM_EMPTY_TIMEOUT=10 MEETY_ROOM_DEPARTURE_TIMEOUT=5 MEETY_ROOM_MAX_PARTICIPANTS=3
export MEETY_RATE_CREATE_PER_MINUTE=1000 MEETY_RATE_JOIN_PER_MINUTE=1000 MEETY_RATE_IDENTITY_PER_MINUTE=1000
# A new test meeting key for every run.
MEETY_TEST_MEETING_KEY="$(node -p "require('crypto').randomBytes(16).toString('base64url')")"
export MEETY_TEST_MEETING_KEY
# Scheduled meetings and the integration API, with new secrets for every run.
MEETY_SCHEDULING_SIGNING_SECRET="$(node -p "require('crypto').randomBytes(32).toString('base64')")"
MEETY_INTEGRATION_API_KEY="$(node -p "require('crypto').randomBytes(32).toString('base64url')")"
MEETY_INTEGRATION_ID=e2e
export MEETY_SCHEDULING_SIGNING_SECRET MEETY_INTEGRATION_ID MEETY_INTEGRATION_API_KEY
# The API reference page, for its browser test.
export MEETY_INTEGRATION_REFERENCE_PAGE=true
api="http://127.0.0.1:${MEETY_APP_PORT:-8080}"

compose() {
  docker compose --project-directory "$compose_dir" --env-file "$compose_dir/presets/local-full.env.example" \
    -p "$project" -f "$compose_dir/compose.yaml" -f "$compose_dir/compose.build.yaml" "$@"
}

cleanup() {
  if [ "${MEETY_E2E_KEEP_STACK:-}" != "1" ]; then
    compose down -v >/dev/null 2>&1 || true
  fi
}
trap cleanup EXIT

printf '== npm ci (e2e)\n'
(cd "$e2e_dir" && npm ci --no-audit)

printf '\n== stack up (local-full, built from this checkout)\n'
compose up -d --build --wait

# LiveKit's SDK for the client without a browser (doc/api/example-media-client.py), for the Python of
# the Playwright image. In node_modules, so it is not committed; npm ci above removes the last one.
printf '\n== LiveKit SDK for Python\n'
python_packages="$e2e_dir/node_modules/.python"
docker run --rm --user "$(id -u):$(id -g)" -e HOME=/tmp -v "$e2e_dir:$e2e_dir" python:3.12-slim \
  pip install --quiet --disable-pip-version-check --no-cache-dir --upgrade --target "$python_packages" -r "$e2e_dir/requirements.txt"

printf '\n== playwright %s\n' "$playwright_version"
status=0
docker run --rm --network host --ipc host \
  -v "$root/doc/images:$root/doc/images:ro" -v "$root/doc/api:$root/doc/api:ro" -e PYTHONPATH="$python_packages" -v "$e2e_dir:$e2e_dir" -w "$e2e_dir" \
  -e CI="${CI:-}" -e MEETY_E2E_BASE_URL="${MEETY_E2E_BASE_URL:-$api}" \
  -e MEETY_E2E_SHOTS="${MEETY_E2E_SHOTS:-}" -e MEETY_E2E_DOC_SHOTS="${MEETY_E2E_DOC_SHOTS:-}" -e MEETY_E2E_PEOPLE="${MEETY_E2E_PEOPLE:-}" \
  -e MEETY_E2E_EMPTY_TIMEOUT="$MEETY_ROOM_EMPTY_TIMEOUT" \
  -e MEETY_E2E_DEPARTURE_TIMEOUT="$MEETY_ROOM_DEPARTURE_TIMEOUT" \
  -e MEETY_E2E_MAX_PARTICIPANTS="$MEETY_ROOM_MAX_PARTICIPANTS" \
  -e MEETY_E2E_TEST_MEETING_KEY="$MEETY_TEST_MEETING_KEY" \
  -e MEETY_E2E_INTEGRATION_KEY="$MEETY_INTEGRATION_API_KEY" \
  "mcr.microsoft.com/playwright:v${playwright_version}-noble" \
  npx playwright test "$@" || status=$?

# LiveKit restart (skipped when only selected tests run): the app reports not ready and refuses to
# start meetings while LiveKit is down, and recovers without a restart of its own.
if [ "$#" -eq 0 ]; then
  printf '\n== resilience: LiveKit restart\n'
  jar="$(mktemp)"
  http() { curl -s -o /dev/null -w '%{http_code}' -c "$jar" -b "$jar" -H "Origin: $api" "$@"; }
  expect() { if [ "$2" = "$3" ]; then echo "ok    $1 ($3)"; else echo "FAIL  $1: expected $2, got $3"; status=1; fi; }
  http -X PUT -H 'Content-Type: application/json' -d '{"displayName":"Resilience check"}' "$api/api/identity" >/dev/null
  compose stop livekit >/dev/null 2>&1
  expect "ready while LiveKit is down" 503 "$(http "$api/health/ready")"
  expect "start while LiveKit is down" 503 "$(http -X POST "$api/api/conferences")"
  expect "app still alive" 200 "$(http "$api/health/live")"
  compose start livekit >/dev/null 2>&1
  for _ in $(seq 1 30); do [ "$(http "$api/health/ready")" = 200 ] && break; sleep 1; done
  expect "ready after LiveKit is back" 200 "$(http "$api/health/ready")"
  expect "start after LiveKit is back" 201 "$(http -X POST "$api/api/conferences")"
  rm -f "$jar"
fi

exit "$status"
