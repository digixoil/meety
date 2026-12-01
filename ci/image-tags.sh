#!/usr/bin/env bash
# Writes the image tags for this build to .tags (one per line; read by plugin-docker-buildx).
#   tag vX.Y.Z      -> X.Y.Z, X.Y, X and sha-<short>   (pre-release vX.Y.Z-rc.1 -> exact tag + sha only)
#   branch main     -> main and sha-<short>
#   anything else   -> sha-<short> (dry-run builds only)
# There is no "latest": deployments reference an immutable version or sha tag.
#
# Usage: ci/image-tags.sh <commit-sha> [git-tag] [branch]
set -euo pipefail

sha="${1:?commit sha required}"
tag="${2:-}"
branch="${3:-}"
short="${sha:0:10}"
tags=("sha-$short")

if [ -n "$tag" ]; then
  version="${tag#v}"
  if [[ ! "$version" =~ ^[0-9]+\.[0-9]+\.[0-9]+(-[0-9A-Za-z.-]+)?$ ]]; then
    echo "tag '$tag' is not v<semver>" >&2
    exit 1
  fi
  tags+=("$version")
  if [[ "$version" != *-* ]]; then
    IFS=. read -r major minor _ <<< "$version"
    tags+=("$major.$minor" "$major")
  fi
elif [ "$branch" = "main" ]; then
  tags+=("main")
fi

printf '%s\n' "${tags[@]}" > .tags
cat .tags
