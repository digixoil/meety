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

printf '\n== playwright %s\n' "$playwright_version"
docker run --rm --network host --ipc host \
  -v "$e2e_dir:$e2e_dir" -w "$e2e_dir" \
  -e CI="${CI:-}" -e MEETY_E2E_BASE_URL="${MEETY_E2E_BASE_URL:-http://127.0.0.1:8080}" \
  "mcr.microsoft.com/playwright:v${playwright_version}-noble" \
  npx playwright test "$@"
