#!/usr/bin/env bash
# Run one fuzz target under libFuzzer (spec §17.5). Linux only.
#
# Usage: scripts/fuzz.sh <unescaper|request> [--seconds N] [--corpus DIR] [-- libFuzzer flags ...]
#   --seconds N   Fuzz for N seconds (default 60).
#   --corpus DIR  Working corpus; new inputs go here (default artifacts/fuzz/corpus/<target>).
#                 The committed seeds in test/corpus/fuzz/<target> are read too, never written.
#   -- ...        Passed to libFuzzer as they are, for example -- -jobs=4 -max_len=8192.
#
# Steps:
#   1. Builds the libfuzzer-dotnet driver with clang (CC, default clang) from a pinned commit, into
#      artifacts/fuzz/driver, unless that build exists already.
#   2. Publishes test/EccentricWare.Web3.RPC.FuzzTests to artifacts/fuzz/bin and instruments the published
#      EccentricWare.Web3.RPC.dll with the sharpfuzz tool from .config/dotnet-tools.json.
#   3. Runs the driver. Crash inputs go to artifacts/fuzz/findings/<target>/.
# Exits with libFuzzer's status: 0 when the time runs out with no finding. Exits 2 on a usage error or a missing
# tool; a failed git fetch, clang build, publish or instrumentation exits with that command's status.
#
# Reproduce a finding with its stack trace (set DOTNET_GCHeapHardLimit=0x80000000 too if it was an OutOfMemoryException):
#   artifacts/fuzz/bin/EccentricWare.Web3.RPC.FuzzTests <target> artifacts/fuzz/findings/<target>/crash-...
set -euo pipefail

repo_root="$(cd "$(dirname "${BASH_SOURCE[0]}")/.." && pwd)"

# libfuzzer-dotnet v2025.05.02.0904 (the release SharpFuzz's libFuzzer guide links to). Keep the full SHA.
driver_repo="https://github.com/Metalnem/libfuzzer-dotnet"
driver_commit="bd39d4e88d715ab460a929943645be2a186cde52"

fuzz_root="$repo_root/artifacts/fuzz"
driver_dir="$fuzz_root/driver"
driver="$driver_dir/libfuzzer-dotnet"
bin_dir="$fuzz_root/bin"
harness_project="$repo_root/test/EccentricWare.Web3.RPC.FuzzTests"
harness="$bin_dir/EccentricWare.Web3.RPC.FuzzTests"

die() {
  echo "fuzz.sh: $*" >&2
  exit 2
}

usage() {
  sed -n '2,8p' "${BASH_SOURCE[0]}" | sed 's/^# \{0,1\}//' >&2
  exit 2
}

(($#)) || usage
target="$1"
shift
case "$target" in
  unescaper | request) ;;
  -h | --help) usage ;;
  *) die "unknown target '$target' (expected unescaper or request)" ;;
esac

seconds=60
corpus="$fuzz_root/corpus/$target"
while (($#)); do
  case "$1" in
    --seconds)
      (($# >= 2)) || die "--seconds needs a value"
      [[ "$2" =~ ^[1-9][0-9]*$ ]] || die "--seconds must be a positive integer, got '$2'"
      seconds="$2"
      shift 2
      ;;
    --corpus)
      (($# >= 2)) || die "--corpus needs a directory"
      corpus="$2"
      shift 2
      ;;
    --)
      shift
      break
      ;;
    *) die "unknown option '$1'" ;;
  esac
done

seeds="$repo_root/test/corpus/fuzz/$target"
findings="$fuzz_root/findings/$target"
[[ -d "$seeds" ]] || die "no seed corpus at $seeds"
[[ "$(uname -s)" == Linux ]] || die "libfuzzer-dotnet runs on Linux only"
cc="${CC:-clang}"
command -v "$cc" >/dev/null || die "$cc is not installed (set CC to a clang with libFuzzer)"
command -v git >/dev/null || die "git is not installed"
command -v dotnet >/dev/null || die "dotnet is not installed"

# 1. Driver. The stamp records the commit, so a changed pin rebuilds it.
if [[ ! -x "$driver" || "$(cat "$driver_dir/commit" 2>/dev/null)" != "$driver_commit" ]]; then
  echo "fuzz.sh: building libfuzzer-dotnet $driver_commit with $cc"
  rm -rf "$driver_dir"
  mkdir -p "$driver_dir/src"
  git -C "$driver_dir/src" init --quiet
  git -C "$driver_dir/src" fetch --quiet --depth 1 "$driver_repo" "$driver_commit"
  git -C "$driver_dir/src" checkout --quiet FETCH_HEAD
  [[ "$(git -C "$driver_dir/src" rev-parse HEAD)" == "$driver_commit" ]] || die "fetched commit does not match $driver_commit"
  "$cc" -O2 -fsanitize=fuzzer "$driver_dir/src/libfuzzer-dotnet.cc" -o "$driver"
  echo "$driver_commit" >"$driver_dir/commit"
fi

# 2. Harness. Start from an empty folder: sharpfuzz refuses to instrument a DLL twice, and an incremental publish
# could keep an instrumented copy. Only the library is instrumented; the harness, SharpFuzz and the BCL are not.
rm -rf "$bin_dir"
dotnet publish "$harness_project" -c Release -o "$bin_dir"
dotnet tool restore --tool-manifest "$repo_root/.config/dotnet-tools.json"
(cd "$repo_root" && dotnet tool run sharpfuzz "$bin_dir/EccentricWare.Web3.RPC.dll")

# 3. Fuzz. libFuzzer ignores the -- flags and the driver reads them: it starts the harness with the target name.
mkdir -p "$corpus" "$findings"
dict=()
if [[ -f "$repo_root/test/corpus/fuzz/$target.dict" ]]; then
  dict=("-dict=$repo_root/test/corpus/fuzz/$target.dict")
fi

# libFuzzer's -rss_limit_mb measures only the driver, not the .NET child, so cap the child's GC heap (hex bytes,
# default 2 GiB). A runaway allocation then ends as an OutOfMemoryException, which libFuzzer records as a crash.
export DOTNET_GCHeapHardLimit="${DOTNET_GCHeapHardLimit:-0x80000000}"

echo "fuzz.sh: fuzzing $target for $seconds s; corpus $corpus; findings $findings"
exec "$driver" \
  -timeout=10 \
  -max_total_time="$seconds" \
  -print_final_stats=1 \
  -artifact_prefix="$findings/" \
  "${dict[@]}" \
  "$@" \
  --target_path="$harness" \
  --target_arg="$target" \
  "$corpus" "$seeds"
