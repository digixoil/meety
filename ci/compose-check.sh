#!/bin/sh
# Validates compose.yaml with the reference .env.example and every preset, using placeholder
# credentials for presets that leave them empty. Needs only the docker compose CLI (no daemon).
#
# POSIX sh (runs in the docker:cli image).
# Usage: sh ci/compose-check.sh
set -eu

root="$(cd "$(dirname "$0")/.." && pwd)"
compose_dir="$root/deploy/compose"
work="$(mktemp -d)"
trap 'rm -rf "$work"' EXIT

failed=0
for example in "$compose_dir/.env.example" "$compose_dir"/presets/*.env.example; do
  name="$(basename "$example")"
  env_file="$work/$name"
  # Placeholder credentials only where the example leaves them empty (servers fill them in).
  sed -e 's/^MEETY_LIVEKIT_API_KEY=$/MEETY_LIVEKIT_API_KEY=ci-placeholder-key/' \
      -e 's/^MEETY_LIVEKIT_API_SECRET=$/MEETY_LIVEKIT_API_SECRET=ci-placeholder-secret-0123456789-0123/' \
      "$example" > "$env_file"
  if (cd "$compose_dir" && docker compose --env-file "$env_file" config -q); then
    printf 'ok    %s\n' "$name"
  else
    printf 'FAIL  %s\n' "$name"
    failed=1
  fi
done

# Standard TURN by default: no peer lists, LiveKit's built-in rules (hardened TURN: set-turn-scope.sh).
if (cd "$compose_dir" && docker compose --env-file "$work/server-edge.env.example" config) | grep -q 'deny_peer_cidrs: \[\]'; then
  echo "ok    TURN standard by default (no peer lists)"
else
  echo "FAIL  the rendered LiveKit configuration does not default to standard TURN"
  failed=1
fi

# A missing secret must stop compose with a clear error.
sed -e 's/^MEETY_LIVEKIT_API_SECRET=.*$/MEETY_LIVEKIT_API_SECRET=/' "$compose_dir/presets/local-full.env.example" > "$work/missing.env"
if (cd "$compose_dir" && docker compose --env-file "$work/missing.env" config -q 2>/dev/null); then
  echo "FAIL  missing MEETY_LIVEKIT_API_SECRET was accepted"
  failed=1
else
  echo "ok    missing secret rejected"
fi

exit "$failed"
