#!/usr/bin/env bash
# Fails when the Docker Hub overview (deploy/dockerhub/README.md) is not pinned to this release:
# every v-prefixed version (links, clone command, prose), image tag and MEETY_VERSION must be the
# release.
# Runs before anything is published, so a release never ships with a stale overview.
# Usage: ci/dockerhub-readme-check.sh <git-tag>     (pre-releases are skipped)
set -euo pipefail

tag="${1:?git tag required}"
version="${tag#v}"
if [[ "$version" == *-* ]]; then
  echo "pre-release $tag: Docker Hub overview not checked"
  exit 0
fi
readme="$(cd "$(dirname "${BASH_SOURCE[0]}")/.." && pwd)/deploy/dockerhub/README.md"
semver='[0-9]+\.[0-9]+\.[0-9]+(-[0-9A-Za-z.-]+)?'
before_v='(^|[ `(]|russlank/meety/(blob/|tree/)?)'
tick='`'

# v-prefixed versions (links, the clone command, prose), image references, the version to set,
# versions in code spans (the tag table) and the table's minor and major version.
# A version that follows ":" or "/" outside the source links (other images) is not checked.
stale="$(
  {
    grep -noE "${before_v}v$semver" "$readme" | grep -vE "v$version\$" || true
    grep -noE "russlank/meety:$semver" "$readme" | grep -vE ":$version\$" || true
    grep -noE "MEETY_VERSION=$semver" "$readme" | grep -vE "=$version\$" || true
    grep -noE "$tick$semver$tick" "$readme" | grep -vE ":$tick$version$tick\$" || true
    # The tag table's row of the minor and major version: `X.Y`, `X`.
    grep -noE "^\| $tick[0-9]+\.[0-9]+$tick, $tick[0-9]+$tick" "$readme" |
      grep -vE ":\| $tick${version%.*}$tick, $tick${version%%.*}$tick\$" || true
  }
)"
if [ -n "$stale" ]; then
  echo "deploy/dockerhub/README.md is not pinned to $tag (line:reference):" >&2
  echo "$stale" >&2
  exit 1
fi
grep -q "russlank/meety:$version" "$readme" ||
  { echo "deploy/dockerhub/README.md does not name russlank/meety:$version" >&2; exit 1; }
echo "Docker Hub overview is pinned to $tag"
