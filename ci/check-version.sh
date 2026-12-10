#!/usr/bin/env bash
# Fails when a release tag does not match the MSBuild version (src/Directory.Build.props), or when
# the compatibility tests would not know this release's integration API (stable releases only).
# Usage: ci/check-version.sh <tag>      (for example v0.1.0)
set -euo pipefail

tag="${1:?tag required}"
root="$(cd "$(dirname "${BASH_SOURCE[0]}")/.." && pwd)"
version="$(dotnet msbuild "$root/src/Meety.Server/Meety.Server.csproj" -getProperty:Version)"

if [ "v$version" != "$tag" ]; then
  echo "tag $tag does not match the build version $version (src/Directory.Build.props)" >&2
  exit 1
fi
echo "tag $tag matches version $version"

if [[ "$version" != *-* ]] && ! cmp "$root/doc/api/integration-openapi-v1.json" \
  "$root/src/Meety.IntegrationTests/Released/integration-openapi-v1.json"; then
  echo "copy doc/api/integration-openapi-v1.json over src/Meety.IntegrationTests/Released/ for this release (doc/development.md, Releasing)" >&2
  exit 1
fi
