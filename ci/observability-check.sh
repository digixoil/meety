#!/usr/bin/env bash
# Grafana stack check (deploy/compose, compose.observability.yaml): starts the stack under its own
# Compose project and ports, drives a meeting through the API (no browser), and checks from the
# outside that each signal arrives where doc/observability.md says, correlated and without what
# must stay out: the join trace holds the browser's report and LiveKit's room event, logs reach
# Loki (LiveKit's with IP addresses masked), metrics reach Prometheus, Grafana's data sources
# answer, and the Docker API proxy refuses what Alloy does not need. Then it removes what it
# created: this project's containers, networks and volumes, nothing else.
#
# Needs Docker with Compose, curl and python3. Not part of CI. Free ports: 28080, 27880-27882,
# 23478, 23000, 29090, 23100, 23200, 32345, 24317, 24318 (another stack may run on the defaults).
#
# Usage: ci/observability-check.sh
#   MEETY_OBS_CHECK_NO_BUILD=1  use the image MEETY_LOCAL_IMAGE (default meety:obs-check) as it is
#   MEETY_OBS_CHECK_KEEP=1      leave the stack running (remove it with the printed command)
#   COMPOSE="docker compose"    the Compose command (it must see this checkout and the temp dir)
set -euo pipefail

root="$(cd "$(dirname "${BASH_SOURCE[0]}")/.." && pwd)"
compose_dir="$root/deploy/compose"
project=meety-obs-check
read -r -a compose <<<"${COMPOSE:-docker compose}"
work="$(mktemp -d)"
env_file="$work/check.env"
jar="$work/cookies"
app=http://127.0.0.1:28080
grafana=http://127.0.0.1:23000
prometheus=http://127.0.0.1:29090
loki=http://127.0.0.1:23100
tempo=http://127.0.0.1:23200
status=0

# The preset, on this project's own names and ports.
sed -e "s/^COMPOSE_PROJECT_NAME=.*/COMPOSE_PROJECT_NAME=$project/" \
    -e "s/^MEETY_EDGE_NETWORK=.*/MEETY_EDGE_NETWORK=$project-edge/" \
    -e "s|^MEETY_PUBLIC_BASE_URL=.*|MEETY_PUBLIC_BASE_URL=$app|" \
    -e "s|^MEETY_LIVEKIT_PUBLIC_URL=.*|MEETY_LIVEKIT_PUBLIC_URL=ws://127.0.0.1:27880|" \
    -e "s|^MEETY_GRAFANA_ROOT_URL=.*|MEETY_GRAFANA_ROOT_URL=$grafana|" \
    "$compose_dir/presets/local-observability.env.example" > "$env_file"
cat >> "$env_file" <<EOF
MEETY_LOCAL_IMAGE=${MEETY_LOCAL_IMAGE:-meety:obs-check}
MEETY_APP_PORT=28080
MEETY_LIVEKIT_HTTP_PORT=27880
MEETY_RTC_TCP_PORT=27881
MEETY_RTC_UDP_PORT=27882
MEETY_TURN_UDP_PORT=23478
MEETY_RTC_BIND=127.0.0.1
MEETY_GRAFANA_PORT=23000
MEETY_PROMETHEUS_PORT=29090
MEETY_LOKI_PORT=23100
MEETY_TEMPO_PORT=23200
MEETY_ALLOY_PORT=32345
MEETY_OTLP_GRPC_PORT=24317
MEETY_OTLP_HTTP_PORT=24318
EOF
grafana_user="$(sed -n 's/^MEETY_GRAFANA_ADMIN_USER=//p' "$env_file")"
grafana_password="$(sed -n 's/^MEETY_GRAFANA_ADMIN_PASSWORD=//p' "$env_file")"
origin="Origin: $app"

stack() { (cd "$compose_dir" && "${compose[@]}" --env-file "$env_file" -p "$project" "$@"); }
code() { curl -s -o /dev/null -w '%{http_code}' -c "$jar" -b "$jar" "$@"; }
expect() { if [ "$2" = "$3" ]; then echo "ok    $1 ($3)"; else echo "FAIL  $1: expected $2, got $3"; status=1; fi; }
# json <expression of d>: from the JSON on stdin; empty when it is not JSON (a service still starting).
json() { python3 -c "import json,sys
try: d=json.load(sys.stdin)
except ValueError: sys.exit()
print($1)"; }
# until_true <seconds> <command...>: polls every second until the command succeeds.
until_true() {
  local seconds="$1"; shift
  for _ in $(seq 1 "$seconds"); do "$@" && return 0; sleep 1; done
  return 1
}

cleanup() {
  if [ "${MEETY_OBS_CHECK_KEEP:-0}" = 1 ]; then
    echo "kept: (cd deploy/compose && ${compose[*]} --env-file $env_file -p $project down -v)"
  else
    stack down -v --remove-orphans >/dev/null 2>&1 || true
    rm -rf "$work"
  fi
}
trap cleanup EXIT
started="$(date -u +%s)"

printf '== start (project %s)\n' "$project"
if [ "${MEETY_OBS_CHECK_NO_BUILD:-0}" = 1 ]; then stack up -d --no-build; else stack up -d --build; fi
until_true 180 test "$(code "$app/health/ready")" = 200 || true
expect "app ready (LiveKit reachable)" 200 "$(code "$app/health/ready")"

printf '\n== a meeting, as a browser drives it\n'
expect "name saved" 200 "$(code -X PUT -H "$origin" -H 'Content-Type: application/json' -d '{"displayName":"Observability check"}' "$app/api/identity")"
key="$(curl -s -c "$jar" -b "$jar" -X POST -H "$origin" "$app/api/conferences" | json 'd.get("key","")')"
expect "meeting started" 22 "${#key}"
joined="$(curl -s -c "$jar" -b "$jar" -X POST -H "$origin" "$app/api/conferences/$key/join")"
participant="$(printf '%s' "$joined" | json 'd.get("participantId","")')"
capability="$(printf '%s' "$joined" | json 'd.get("diagnostics") or ""')"
expect "diagnostics capability issued" yes "$([ ${#capability} -gt 40 ] && echo yes || echo no)"
report() { printf '{"capability":"%s","events":[{"name":"session.connect","outcome":"ok","durationMs":300,"ageMs":100}]}' "$1"; }
expect "browser report with the capability" 204 "$(code -X POST -H "$origin" -H 'Content-Type: application/json' -d "$(report "$capability")" "$app/api/diagnostics/browser")"
expect "browser report naming the participant only" 403 "$(code -X POST -H "$origin" -H 'Content-Type: application/json' -d "$(report "$participant")" "$app/api/diagnostics/browser")"
expect "LiveKit's webhook path not served by Traefik's rule" yes \
  "$(stack config | grep -qF '!PathPrefix(`/system/livekit/`)' && echo yes || echo no)"

printf '\n== Grafana and its data sources\n'
until_true 90 test "$(code "$grafana/api/health")" = 200 || true
expect "Grafana up" 200 "$(code "$grafana/api/health")"
for source in prometheus loki tempo; do
  health() { curl -s -u "$grafana_user:$grafana_password" "$grafana/api/datasources/uid/$source/health" | json 'd.get("status","")'; }
  until_true 60 test "$(health)" = OK || true
  expect "data source $source" OK "$(health)"
done

printf '\n== traces (Tempo): one participation in one trace\n'
traces() { # traces <TraceQL>: how many traces match since the start
  curl -s -G "$tempo/api/search" --data-urlencode "q=$1" --data-urlencode "start=$((started - 60))" \
    --data-urlencode "end=$(($(date -u +%s) + 60))" | json 'len(d.get("traces") or [])'
}
browser_q='{ span.meety.telemetry.origin = "browser" && span.meety.correlated = true && name = "browser session.connect" }'
until_true 90 test "$(traces "$browser_q")" -gt 0 || true
expect "browser report in the join's trace" yes "$([ "$(traces "$browser_q")" -gt 0 ] && echo yes || echo no)"
room_q='{ name = "livekit room_started" && span.meety.correlated = true && span.meety.telemetry.origin = "livekit_webhook" }'
until_true 60 test "$(traces "$room_q")" -gt 0 || true
expect "LiveKit's room_started in the creation's trace" yes "$([ "$(traces "$room_q")" -gt 0 ] && echo yes || echo no)"

printf '\n== logs (Loki)\n'
lines() { # lines <LogQL>: the matching lines since the start, one per line
  curl -s -G "$loki/loki/api/v1/query_range" --data-urlencode "query=$1" --data-urlencode "start=$((started - 60))000000000" \
    --data-urlencode limit=5000 | json '"\n".join(l for s in d["data"]["result"] for _, l in s["values"])'
}
until_true 90 test -n "$(lines '{service_name="meety"} |= "Browser session.connect"')" || true
expect "app log of the browser report" yes "$([ -n "$(lines '{service_name="meety"} |= "Browser session.connect"')" ] && echo yes || echo no)"
expect "refused report logged" yes "$([ -n "$(lines '{service_name="meety"} |= "Browser report refused"')" ] && echo yes || echo no)"
until_true 60 test -n "$(lines '{service_name="livekit"}')" || true
livekit_lines="$(lines '{service_name="livekit"}')"
expect "LiveKit's logs collected" yes "$([ -n "$livekit_lines" ] && echo yes || echo no)"
unmasked="$(printf '%s\n' "$livekit_lines" | grep -oE '\b([0-9]{1,3}\.){3}[0-9]{1,3}\b' | grep -vc '^0\.0\.0\.0$' || true)"
expect "IPv4 addresses masked in LiveKit's logs" 0 "$unmasked"
app_lines="$(lines '{service_name="meety"}')"
for value in "$key" "$participant" "$capability"; do
  if printf '%s' "$app_lines" | grep -qF "$value"; then echo "FAIL  the app's logs hold an invitation key, participant id or capability"; status=1; fi
done

printf '\n== metrics (Prometheus)\n'
series() { curl -s -G "$prometheus/api/v1/query" --data-urlencode "query=$1" | json 'len(d["data"]["result"])'; }
until_true 90 test "$(series 'meety_browser_connect_duration_seconds_count')" -gt 0 || true
expect "app's browser metrics (OTLP)" yes "$([ "$(series 'meety_browser_connect_duration_seconds_count')" -gt 0 ] && echo yes || echo no)"
until_true 60 test "$(series 'probe_success{job=~".*meety-ready"} == 1')" -gt 0 || true
expect "readiness probed" 1 "$(series 'probe_success{job=~".*meety-ready"} == 1')"
until_true 60 test "$(series 'up{job="livekit"} == 1')" -gt 0 || true
expect "LiveKit's metrics scraped" 1 "$(series 'up{job="livekit"} == 1')"

printf '\n== Docker API proxy: only what Alloy needs\n'
alloy="$(stack ps -q alloy)"
probe() { # probe <wget arguments>: the HTTP status the proxy gives Alloy's address
  docker run --rm --network "container:$alloy" alpine:3 sh -c "wget -q -O /dev/null -S $* 2>&1 | awk '/^ *HTTP\\//{print \$2; exit}'"
}
livekit_id="$(stack ps -q livekit)"
expect "container list allowed" 200 "$(probe "http://docker-api:2375/containers/json")"
expect "container files refused" 403 "$(probe "'http://docker-api:2375/containers/$livekit_id/archive?path=/'")"
expect "container creation refused" 405 "$(probe "--post-data '{}' http://docker-api:2375/containers/create")"

printf '\n'
if [ "$status" = 0 ]; then echo "observability check passed"; else echo "observability check FAILED"; fi
exit "$status"
