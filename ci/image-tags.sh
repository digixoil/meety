#!/usr/bin/env bash
# Writes the image tags for this build to .tags (one per line; read by plugin-docker-buildx).
#   tag vX.Y.Z          -> X.Y.Z, X.Y, X, latest
#   tag vX.Y.Z-pre.N    -> X.Y.Z-pre.N only (pre-releases never move X.Y, X or latest)
#   branch main         -> dev (moving tag for test deployments)
#   branch feature/NAME -> feature-NAME (moving tag per feature branch, for testing the branch on a
#                          test server; NAME lowercased, characters a tag cannot hold become '-')
#   branch fix/NAME     -> fix-NAME (the same for fix branches)
#   branch integration/NAME -> integration-NAME (the same; a branch that only tries others together)
# No commit-SHA tags: every published tag is either a release or a moving tag, so the registry
# does not accumulate one image per commit. Production deployments pin X.Y.Z (or a digest).
# The feature-, fix- and integration- prefixes keep branch tags apart from dev, latest and versions; delete a branch's tag
# from the registry when the branch is merged or dropped.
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
elif [[ "$branch" == feature/* || "$branch" == fix/* || "$branch" == integration/* ]]; then
  kind="${branch%%/*}"
  # A tag holds [A-Za-z0-9_.-], 128 characters at most, and cannot start with '.' or '-'.
  name="$(printf '%s' "${branch#*/}" | tr '[:upper:]' '[:lower:]' | tr -c 'a-z0-9._-' '-' \
    | tr -s '-' | sed -e 's/^[-.]*//' -e 's/[-.]*$//' | cut -c1-120)"
  if [ -z "$name" ]; then
    echo "branch '$branch' gives no usable image tag" >&2
    exit 1
  fi
  tags+=("$kind-$name")
else
  echo "no image tags for branch '${branch:-<none>}': images are published from main, feature/*, fix/*, integration/* and v* tags only" >&2
  exit 1
fi

printf '%s\n' "${tags[@]}" > .tags
cat .tags
