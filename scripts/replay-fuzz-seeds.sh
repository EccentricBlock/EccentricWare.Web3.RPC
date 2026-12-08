#!/usr/bin/env bash
# Replay the committed fuzz seed corpora through the uninstrumented harness (spec §17.5), well under a second.
# ci.yml and release.yml run it after the Release build, so a broken harness or a seed that now violates a property
# fails there instead of in the weekly fuzz job.
#
# Usage: scripts/replay-fuzz-seeds.sh [--harness FILE] [--corpus DIR]
#   --harness FILE  The built harness
#                   (default test/EccentricWare.Web3.RPC.FuzzTests/bin/Release/net10.0/EccentricWare.Web3.RPC.FuzzTests).
#   --corpus DIR    Holds one seed folder per target: unescaper and request (default test/corpus/fuzz).
#
# Exits 0 only when each target replayed at least one seed, the harness reported as many inputs as the folder holds,
# and no property was violated. Exits 1 when a seed folder is missing or empty, the harness fails, or its count differs.
# Exits 2 on a usage error or a missing harness.
set -euo pipefail

repo_root="$(cd "$(dirname "${BASH_SOURCE[0]}")/.." && pwd)"
harness="$repo_root/test/EccentricWare.Web3.RPC.FuzzTests/bin/Release/net10.0/EccentricWare.Web3.RPC.FuzzTests"
corpus="$repo_root/test/corpus/fuzz"
targets=(unescaper request)

usage() {
  echo "replay-fuzz-seeds: $*" >&2
  exit 2
}

fail() {
  echo "replay-fuzz-seeds: $*" >&2
  exit 1
}

while (($#)); do
  case "$1" in
    --harness)
      (($# >= 2)) || usage "--harness needs a file"
      harness="$2"
      shift 2
      ;;
    --corpus)
      (($# >= 2)) || usage "--corpus needs a directory"
      corpus="$2"
      shift 2
      ;;
    *) usage "unknown argument '$1'" ;;
  esac
done

[[ -x "$harness" ]] || usage "no harness at $harness; build the solution in Release first"

for target in "${targets[@]}"; do
  seeds="$corpus/$target"
  [[ -d "$seeds" ]] || fail "no seed folder for $target at $seeds"
  # Seeds are the regular, non-hidden files directly inside the folder; the harness enumerates the same set, so a
  # lone .gitkeep is not a seed. tr strips the padding BSD wc adds.
  expected="$(find "$seeds" -mindepth 1 -maxdepth 1 -type f ! -name '.*' | wc -l | tr -d '[:space:]')"
  ((expected > 0)) || fail "the $target seed folder $seeds is empty"

  status=0
  output="$("$harness" "$target" "$seeds" 2>&1)" || status=$?
  printf '%s: %s\n' "$target" "$output"
  ((status == 0)) || fail "$target replay failed (exit $status)"
  replayed="$(sed -n 's/^Replayed \([0-9][0-9]*\) input(s) with no property violation\.$/\1/p' <<<"$output" | tail -n 1)"
  if [[ ! "$replayed" =~ ^[0-9]+$ ]] || ((10#$replayed != expected)); then
    fail "$target replayed ${replayed:-no} inputs, but $seeds holds $expected"
  fi
done

echo "replay-fuzz-seeds: every target replayed its seeds with no property violation"
