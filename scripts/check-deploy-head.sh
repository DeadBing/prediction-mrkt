#!/usr/bin/env bash
set -eu
candidate=${1:?Missing candidate commit}
remote_main=$(git ls-remote --exit-code origin refs/heads/main)
if [[ "$remote_main" != "$candidate"$'\trefs/heads/main' ]]; then
  echo 'Deployment skipped because the candidate is no longer the head of main.' >&2
  exit 1
fi
