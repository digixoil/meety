#!/usr/bin/env bash
# Fails when a release tag does not match the MSBuild version (src/Directory.Build.props).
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
