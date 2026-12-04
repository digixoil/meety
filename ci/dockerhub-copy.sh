#!/bin/sh
# Copies a release image from the project registry to Docker Hub without rebuilding, so both
# registries serve the same digest (and the same provenance attestation). The tags come from
# .tags (written by ci/image-tags.sh): X.Y.Z, X.Y, X, latest. Only final releases go to Docker Hub:
# no dev, no pre-releases.
#
# Usage: ci/dockerhub-copy.sh <git-tag>
# Environment: SOURCE_USERNAME, SOURCE_PASSWORD, DOCKERHUB_USERNAME, DOCKERHUB_TOKEN;
#   optional SOURCE_REPO (registry.digixoil.se/meety), TARGET_REPO (docker.io/russlank/meety).
# Needs the docker CLI with buildx and POSIX sh; no Docker daemon (imagetools talks to the
# registries directly).
set -eu

tag="${1:?git tag required}"
version="${tag#v}"
case "$version" in
  *-*) echo "pre-release $tag: not published to Docker Hub"; exit 0 ;;
esac

source_repo="${SOURCE_REPO:-registry.digixoil.se/meety}"
target_repo="${TARGET_REPO:-docker.io/russlank/meety}"
[ -s .tags ] || { echo ".tags is missing (run ci/image-tags.sh first)" >&2; exit 1; }
[ "$(head -n 1 .tags)" = "$version" ] || { echo ".tags does not start with $version" >&2; exit 1; }

printf '%s' "${SOURCE_PASSWORD:?}" |
  docker login -u "${SOURCE_USERNAME:?}" --password-stdin "${source_repo%%/*}"
printf '%s' "${DOCKERHUB_TOKEN:?}" |
  docker login -u "${DOCKERHUB_USERNAME:?}" --password-stdin docker.io

set --
while read -r moving; do
  [ -z "$moving" ] || set -- "$@" --tag "$target_repo:$moving"
done < .tags
docker buildx imagetools create "$@" "$source_repo:$version"

digest() { docker buildx imagetools inspect "$1" --format '{{json .Manifest.Digest}}'; }
source_digest="$(digest "$source_repo:$version")"
target_digest="$(digest "$target_repo:$version")"
[ "$source_digest" = "$target_digest" ] ||
  { echo "digest differs: $source_digest (source) vs $target_digest (Docker Hub)" >&2; exit 1; }
echo "Docker Hub $target_repo: $(tr '\n' ' ' < .tags)-> $target_digest"
