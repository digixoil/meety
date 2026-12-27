#!/bin/sh
# Validates compose.yaml (and the overlays a preset names) with the reference .env.example and every preset, using placeholder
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

# Telemetry off by default: no LiveKit metrics port, no webhooks, Standard profile.
rendered="$(cd "$compose_dir" && docker compose --env-file "$work/server-edge.env.example" config)"
if printf '%s' "$rendered" | grep -q 'prometheus_port: 0' && printf '%s' "$rendered" | grep -q 'urls: \[\]' \
  && printf '%s' "$rendered" | grep -q 'Meety__Observability__Profile: Standard' \
  && ! printf '%s' "$rendered" | grep -q 'docker.sock'; then
  echo "ok    telemetry off by default (Standard profile, no LiveKit metrics or webhooks, no Docker socket)"
else
  echo "FAIL  the rendered stack does not default to Standard without LiveKit metrics, webhooks and Docker socket"
  failed=1
fi

# Names between the containers belong to this project alone: "app" and "livekit" can be in other stacks of
# the proxy's network too, and Docker would mix their addresses.
rendered="$(cd "$compose_dir" && COMPOSE_PROJECT_NAME=second docker compose --env-file "$work/server-edge.env.example" config)"
for expected in 'Meety__LiveKit__ApiUrl: http://second-livekit:7880' '- second-livekit' '- second-app'; do
  if ! printf '%s' "$rendered" | grep -qF -- "$expected"; then
    echo "FAIL  '$expected' missing: containers must call each other by names of their own project"
    failed=1
  fi
done
[ "$failed" = 0 ] && echo "ok    containers call each other by names of their own project"

# LiveKit takes media only on the edge network's interface, never on the internal one.
rendered="$(cd "$compose_dir" && docker compose --env-file "$work/server-edge.env.example" config)"
if printf '%s' "$rendered" | grep -qF 'interface_name: media0' && printf '%s' "$rendered" | grep -qF 'includes: [media0]'; then
  echo "ok    LiveKit media only on the edge interface"
else
  echo "FAIL  LiveKit must take media only on the edge interface media0"
  failed=1
fi

# The observability preset adds the Grafana stack and turns the app and LiveKit telemetry on.
rendered="$(cd "$compose_dir" && docker compose --env-file "$work/local-observability.env.example" config)"
for expected in 'prometheus_port: 6789' 'http://meety-observe-app:8080/system/livekit/webhook' 'Meety__Observability__Profile: Diagnostic' \
  'OTEL_EXPORTER_OTLP_ENDPOINT: http://alloy:4317' 'MEETY_DOCKER_API: tcp://docker-api:2375' \
  'image: grafana/grafana' 'image: grafana/alloy' 'image: grafana/loki' 'image: grafana/tempo' 'image: prom/prometheus' \
  'image: wollomatic/socket-proxy' '!PathPrefix(`/system/livekit/`)'; do
  if ! printf '%s' "$rendered" | grep -qF "$expected"; then
    echo "FAIL  local-observability: '$expected' missing from the rendered stack"
    failed=1
  fi
done
# Only the proxy holds the Docker socket.
if [ "$(printf '%s' "$rendered" | grep -c 'docker.sock')" != 2 ]; then
  echo "FAIL  local-observability: the Docker socket is mounted elsewhere than the proxy"
  failed=1
fi
[ "$failed" = 0 ] && echo "ok    observability stack wired (app, LiveKit, Grafana, Alloy via the Docker API proxy, Loki, Tempo, Prometheus)"

# A missing secret must stop compose with a clear error.
sed -e 's/^MEETY_LIVEKIT_API_SECRET=.*$/MEETY_LIVEKIT_API_SECRET=/' "$compose_dir/presets/local-full.env.example" > "$work/missing.env"
if (cd "$compose_dir" && docker compose --env-file "$work/missing.env" config -q 2>/dev/null); then
  echo "FAIL  missing MEETY_LIVEKIT_API_SECRET was accepted"
  failed=1
else
  echo "ok    missing secret rejected"
fi

exit "$failed"
