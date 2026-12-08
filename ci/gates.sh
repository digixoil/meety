#!/usr/bin/env bash
# Quality gates: the same script runs locally, on Woodpecker and (later) on GitHub Actions.
#
# Usage: ci/gates.sh [all|dotnet|web] [branch] [repository-url]
#   all     (default) both sections; needs the .NET SDK and Node.js
#   dotnet  restore (locked), build Release, tests, format check
#   web     npm ci, format check, lint, type check, unit tests, production build, audit;
#           end-to-end project type check (the tests themselves run with ci/e2e.sh)
set -euo pipefail

section="${1:-all}"
branch="${2:-}"
repository_url="${3:-}"
root="$(cd "$(dirname "${BASH_SOURCE[0]}")/.." && pwd)"

step() { printf '\n== %s\n' "$1"; }

run_dotnet() {
  cd "$root/src"
  local props=(-p:ContinuousIntegrationBuild=true)
  [ -n "$branch" ] && props+=("-p:SourceBranch=$branch")
  [ -n "$repository_url" ] && props+=("-p:RepositoryUrl=$repository_url")
  step "dotnet restore (locked)"; dotnet restore Meety.slnx --locked-mode
  step "dotnet build";            dotnet build Meety.slnx -c Release --no-restore "${props[@]}"
  step "dotnet test";             dotnet test --solution Meety.slnx -c Release --no-build
  step "dotnet format";           dotnet format Meety.slnx --verify-no-changes --no-restore
  # Compose, Kubernetes, CI, the contract tests and the development stack run the same LiveKit.
  step "LiveKit image pins agree"
  local pins
  pins="$( (grep -rhoE 'livekit/livekit-server:v[0-9][0-9.]*' "$root/deploy" "$root/.woodpecker" "$root/src/Meety.IntegrationTests" --include='*.yaml' --include='*.example' --include='*.cs';
            sed -nE 's/.*Tag = "(v[0-9][0-9.]*)".*/livekit\/livekit-server:\1/p' "$root/src/Meety.AppHost/LiveKitDevelopment.cs") | sort -u)"
  if [ "$(printf '%s\n' "$pins" | grep -c .)" -ne 1 ]; then
    printf 'LiveKit images differ:\n%s\n' "$pins" >&2
    exit 1
  fi
  echo "$pins"
}

run_web() {
  cd "$root/src/Meety.Web"
  step "npm ci";        npm ci --no-audit
  step "format";        npm run format:check
  step "lint";          npm run lint
  step "typecheck";     npm run typecheck
  step "unit tests";    npm test
  local built
  built="$(mktemp -d)"
  step "build";         npx vite build --outDir "$built" --emptyOutDir
  # The Content-Security-Policy allows fonts and styles only from the site itself.
  step "no inlined fonts"
  if grep -l 'data:font' "$built"/assets/*.css; then
    echo "a font is inlined as a data: URL; the Content-Security-Policy blocks it" >&2
    exit 1
  fi
  step "npm audit";     npm audit --omit=dev --audit-level=high
  cd "$root/src/Meety.E2E"
  step "e2e npm ci";    npm ci --no-audit
  step "e2e typecheck"; npm run typecheck
}

case "$section" in
  all)    run_dotnet; run_web ;;
  dotnet) run_dotnet ;;
  web)    run_web ;;
  *)      echo "unknown section: $section (all|dotnet|web)" >&2; exit 2 ;;
esac

step "gates passed ($section)"
