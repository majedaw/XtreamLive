#!/usr/bin/env bash
# Picks the version for the next Windows release (used by .github/workflows/windows.yml).
#
# Windows releases are tagged vX.Y.Z. The ios-* and tv-* tags in the same repo are ignored.
#   REQUESTED_VERSION  optional X.Y.Z; must be higher than every existing vX.Y.Z tag
#   HEAD_SHA           commit being released; when no version is requested and the newest vX.Y.Z tag
#                      already points at it, nothing is released (skip=true)
#   TAG_LIST_FILE      optional file in `git ls-remote --tags` format, instead of asking origin
#
# Writes version, tag, previous_tag (empty if none) and skip to $GITHUB_OUTPUT, or prints them.
set -euo pipefail

requested="${REQUESTED_VERSION:-}"
requested="${requested#v}"
head_sha="${HEAD_SHA:-}"

if [[ -n "${TAG_LIST_FILE:-}" ]]; then
  refs="$(cat "$TAG_LIST_FILE")"
else
  refs="$(git ls-remote --tags origin)"
fi

# "<sha> refs/tags/vX.Y.Z" or, for annotated tags, also "<sha> refs/tags/vX.Y.Z^{}" (the commit).
declare -A commit_of=()
while read -r sha ref; do
  [[ -z "${ref:-}" ]] && continue
  name="${ref#refs/tags/}"
  peeled=false
  if [[ "$name" == *'^{}' ]]; then name="${name%'^{}'}"; peeled=true; fi
  [[ "$name" =~ ^v[0-9]+\.[0-9]+\.[0-9]+$ ]] || continue
  if $peeled || [[ -z "${commit_of[$name]:-}" ]]; then commit_of[$name]="$sha"; fi
done <<< "$refs"

previous_tag=""
if (( ${#commit_of[@]} > 0 )); then
  previous_tag="$(printf '%s\n' "${!commit_of[@]}" | sed 's/^v//' | sort -t. -k1,1n -k2,2n -k3,3n | tail -n1)"
  previous_tag="v$previous_tag"
fi

version_gt() {  # true if $1 > $2 (both X.Y.Z)
  [[ "$1" != "$2" && "$(printf '%s\n%s\n' "$1" "$2" | sort -t. -k1,1n -k2,2n -k3,3n | tail -n1)" == "$1" ]]
}

skip=false
if [[ -n "$requested" ]]; then
  [[ "$requested" =~ ^[0-9]+\.[0-9]+\.[0-9]+$ ]] || { echo "::error::Version '$requested' is not in X.Y.Z form." >&2; exit 1; }
  if [[ -n "$previous_tag" ]] && ! version_gt "$requested" "${previous_tag#v}"; then
    echo "::error::Version $requested must be higher than the latest Windows release ${previous_tag#v}, or installed apps won't update to it." >&2
    exit 1
  fi
  version="$requested"
elif [[ -n "$previous_tag" ]]; then
  IFS=. read -r major minor patch <<< "${previous_tag#v}"
  version="$major.$minor.$((patch + 1))"
  if [[ -n "$head_sha" && "${commit_of[$previous_tag]}" == "$head_sha" ]]; then
    echo "::notice::$previous_tag was already released from $head_sha; nothing to do." >&2
    skip=true
  fi
else
  version="1.0.0"
fi

result="version=$version
tag=v$version
previous_tag=$previous_tag
skip=$skip"
if [[ -n "${GITHUB_OUTPUT:-}" ]]; then
  echo "$result" >> "$GITHUB_OUTPUT"
fi
echo "$result"
