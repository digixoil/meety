#!/usr/bin/env bash
# Writes the image tags for this build to .tags (one per line; read by plugin-docker-buildx).
#   tag vX.Y.Z          -> X.Y.Z, X.Y, X, latest
#   tag vX.Y.Z-pre.N    -> X.Y.Z-pre.N only (pre-releases never move X.Y, X or latest)
#   branch main         -> dev (moving tag for test deployments)
# No commit-SHA tags: every published tag is either a release or a moving tag, so the registry
# does not accumulate one image per commit. Production deployments pin X.Y.Z (or a digest).
#
# Usage: ci/image-tags.sh [git-tag] [branch]
set -euo pipefail

tag="${1:-}"
branch="${2:-}"
tags=()

if [ -n "$tag" ]; then
  version="${tag#v}"
  if [ "$version" = "$tag" ] || [[ ! "$version" =~ ^[0-9]+\.[0-9]+\.[0-9]+(-[0-9A-Za-z.-]+)?$ ]]; then
    echo "tag '$tag' is not v<semver>" >&2
    exit 1
  fi
  tags+=("$version")
  if [[ "$version" != *-* ]]; then
    IFS=. read -r major minor _ <<< "$version"
    tags+=("$major.$minor" "$major" "latest")
  fi
elif [ "$branch" = "main" ]; then
  tags+=("dev")
else
  echo "no image tags for branch '${branch:-<none>}': images are published from main and v* tags only" >&2
  exit 1
fi

printf '%s\n' "${tags[@]}" > .tags
cat .tags
