#!/usr/bin/env bash
# Sets the media address of a local stack in deploy/compose/.env.
#
# Browsers never use the loopback interface for WebRTC media, so LiveKit must advertise an
# address the browser reaches from its real network interface: this machine's LAN IPv4 address.
# The media ports are then published on all interfaces (MEETY_RTC_BIND=0.0.0.0); joining still
# requires a token from Meety.
#
# Usage (from deploy/compose, after copying a local preset to .env):
#   ./set-local-ip.sh              detect the address
#   ./set-local-ip.sh 192.168.1.20 use this address
#   ./set-local-ip.sh --print      only print the detected address
# Then: docker compose up -d --wait   (restarts LiveKit with the new address)
set -euo pipefail

cd "$(dirname "${BASH_SOURCE[0]}")"
print_only=false
if [ "${1:-}" = "--print" ]; then
  print_only=true
  shift
fi
[ "$print_only" = true ] || [ -f .env ] || { echo "no .env here: copy a preset first (cp presets/local-full.env.example .env)" >&2; exit 1; }

detect() {
  # WSL with Docker Desktop: ports are published on Windows, so use the Windows LAN address.
  if grep -qi microsoft /proc/version 2>/dev/null && command -v powershell.exe >/dev/null 2>&1; then
    powershell.exe -NoProfile -Command \
      "(Get-NetIPConfiguration | Where-Object { \$_.IPv4DefaultGateway -ne \$null -and \$_.NetAdapter.Status -eq 'Up' } | Select-Object -First 1).IPv4Address.IPAddress" \
      2>/dev/null | tr -d '\r'
    return
  fi
  # macOS
  if [ "$(uname -s)" = "Darwin" ]; then
    local interface
    interface="$(route -n get default 2>/dev/null | awk '/interface:/ {print $2}')"
    [ -n "$interface" ] && ipconfig getifaddr "$interface"
    return
  fi
  # Linux: source address of the default route.
  ip -4 route get 1.1.1.1 2>/dev/null | awk '{for (i = 1; i < NF; i++) if ($i == "src") {print $(i + 1); exit}}'
}

address="${1:-$(detect)}"
if [[ ! "$address" =~ ^[0-9]{1,3}(\.[0-9]{1,3}){3}$ ]] || [[ "$address" == 127.* ]]; then
  echo "could not determine a LAN IPv4 address (got '${address}'); pass it explicitly: ./set-local-ip.sh <address>" >&2
  exit 1
fi
if [ "$print_only" = true ]; then
  echo "$address"
  exit 0
fi

set_value() {
  if grep -q "^$1=" .env; then
    sed -i.bak "s|^$1=.*|$1=$2|" .env && rm -f .env.bak
  else
    printf '%s=%s\n' "$1" "$2" >> .env
  fi
}

set_value MEETY_RTC_NODE_IP "$address"
set_value MEETY_RTC_BIND 0.0.0.0
echo "MEETY_RTC_NODE_IP=$address and MEETY_RTC_BIND=0.0.0.0 written to $(pwd)/.env"
echo "apply with: docker compose up -d --wait"
