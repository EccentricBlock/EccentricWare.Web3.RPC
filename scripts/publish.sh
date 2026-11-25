#!/usr/bin/env bash
# Push the packed EccentricWare.Web3.RPC package to nuget.org (spec §16.4).
#
# Usage:
#   scripts/publish.sh --confirm <version>
#       Local use. Without NUGET_API_KEY this is a dry run (exit 0). With the key it runs the
#       gates, shuts down build servers, then pushes. The gates restore packages from nuget.org
#       while this process still holds the key, so for a real release prefer the two modes below.
#   scripts/publish.sh --gates-only --confirm <version>
#       Runs the licence gate and the strict G6 gate and records the package hashes in
#       <package dir>/publish-gates.sha256. Refuses to run if NUGET_API_KEY is set.
#   NUGET_API_KEY=<key> scripts/publish.sh --push --confirm <version>
#       Pushes only. Refuses unless --gates-only passed for these exact package files.
#
# Every mode refuses (exit 1) when --confirm is missing or differs from the .nupkg version,
# or when the .snupkg is missing. Run scripts/pack.sh first.
#
# Test hooks (scripts/tests/run.sh): PUBLISH_PACKAGE_DIR replaces artifacts/packages and
# PUBLISH_CHECK_DEPENDENCIES replaces scripts/check-dependencies.sh. Each one prints a warning,
# and both are refused in a release run (CI=true with GITHUB_REF under refs/tags/).
set -euo pipefail

repo_root="$(cd "$(dirname "${BASH_SOURCE[0]}")/.." && pwd)"
source_url="https://api.nuget.org/v3/index.json"

die() {
  echo "publish: $*" >&2
  exit 1
}

for hook in PUBLISH_PACKAGE_DIR PUBLISH_CHECK_DEPENDENCIES; do
  if [[ -n "${!hook:-}" ]]; then
    if [[ "${CI:-}" == true && "${GITHUB_REF:-}" == refs/tags/* ]]; then
      die "test hook $hook is not allowed in a release run"
    fi
    echo "publish: warning: test hook $hook is set to ${!hook}" >&2
  fi
done
package_dir="${PUBLISH_PACKAGE_DIR:-$repo_root/artifacts/packages}"
check_dependencies="${PUBLISH_CHECK_DEPENDENCIES:-$repo_root/scripts/check-dependencies.sh}"
marker="$package_dir/publish-gates.sha256"

# Keep the key out of the environment of every child process. Only the push command receives
# it, as an argument. /proc/<pid>/environ of this process still shows the original environment,
# which is why release.yml runs --gates-only in a separate job that has no secret.
api_key="${NUGET_API_KEY:-}"
unset NUGET_API_KEY
# No MSBuild worker node may outlive a gate build and watch the push command line.
export MSBUILDDISABLENODEREUSE=1

mode="default"
confirm=""
while (($#)); do
  case "$1" in
    --confirm)
      [[ -n "${2:-}" ]] || die "--confirm needs a version"
      confirm="$2"
      shift 2
      ;;
    --gates-only | --push)
      [[ "$mode" == "default" ]] || die "give at most one of --gates-only and --push"
      mode="${1#--}"
      shift
      ;;
    -h | --help)
      sed -n '2,22p' "$0"
      exit 0
      ;;
    *) die "unknown argument: $1" ;;
  esac
done

if [[ "$mode" == "gates-only" && -n "$api_key" ]]; then
  die "--gates-only must run without NUGET_API_KEY in the environment"
fi
if [[ "$mode" != "default" && -z "$confirm" ]]; then
  die "--$mode needs --confirm <version>"
fi
if [[ "$mode" == "push" && -z "$api_key" ]]; then
  die "--push needs NUGET_API_KEY"
fi

shopt -s nullglob
packages=("$package_dir"/EccentricWare.Web3.RPC.*.nupkg)
shopt -u nullglob
((${#packages[@]} == 1)) ||
  die "expected one EccentricWare.Web3.RPC .nupkg in $package_dir, found ${#packages[@]}; run scripts/pack.sh first"
nupkg="${packages[0]}"

nuspec="$(unzip -p "$nupkg" 'EccentricWare.Web3.RPC.nuspec')" || die "no .nuspec in $nupkg"
version="$(sed -n 's:.*<version>\([^<]*\)</version>.*:\1:p' <<<"$nuspec" | head -n 1)"
[[ -n "$version" ]] || die "could not read the version from $nupkg"
snupkg="${nupkg%.nupkg}.snupkg"
[[ -f "$snupkg" ]] || die "symbols package $(basename "$snupkg") is missing; run scripts/pack.sh"

echo "Package: $(basename "$nupkg") (version $version)"
echo "Symbols: $(basename "$snupkg")"

if [[ -n "$confirm" && "$confirm" != "$version" ]]; then
  die "refusing to publish: --confirm $confirm does not match package version $version"
fi

package_hashes() {
  (cd "$package_dir" && sha256sum -- "$(basename "$nupkg")" "$(basename "$snupkg")")
}

run_gates() {
  rm -f "$marker"

  # Hash before the gates run: the G6 gate executes third-party package code, which could
  # replace the files. The record holds these hashes only if the files are unchanged afterwards.
  local before after
  before="$(package_hashes)" || die "cannot hash the package files"

  # Licence gate: the package must carry the LICENSE file it declares.
  # Capture the listing first: grep -q on a pipe can end it early and trip pipefail.
  local entries
  entries="$(unzip -Z1 "$nupkg")" || die "cannot list $nupkg"
  grep -qx 'LICENSE' <<<"$entries" || die "licence gate failed: LICENSE is not in $nupkg"

  # G6 gate (spec §4.4): publishing is blocked while forbidden dependencies remain.
  "$check_dependencies" --strict || die "G6 gate failed; publishing is blocked (risk R5)"

  after="$(package_hashes)" || die "cannot hash the package files"
  [[ "$after" == "$before" ]] || die "package files changed while the gates ran; no gate record written"
  printf '%s\n' "$before" >"$marker" || die "cannot record package hashes"
  echo "Gates passed; recorded hashes in $(basename "$marker")"
}

push_package() {
  # dotnet nuget push also pushes the matching .snupkg from the same folder.
  dotnet nuget push "$nupkg" --api-key "$api_key" --source "$source_url" --skip-duplicate
}

case "$mode" in
  gates-only)
    run_gates
    ;;
  push)
    [[ -f "$marker" ]] || die "no gate record ($(basename "$marker")); run --gates-only first"
    current="$(package_hashes)" || die "cannot hash the package files"
    [[ "$current" == "$(cat "$marker")" ]] || die "package files changed since the gates ran (hash mismatch)"
    push_package
    ;;
  default)
    if [[ -z "$api_key" || -z "$confirm" ]]; then
      echo "Dry run: NUGET_API_KEY and --confirm $version are both required to push."
      echo "Would run: dotnet nuget push $(basename "$nupkg") --source $source_url --skip-duplicate"
      exit 0
    fi
    run_gates
    dotnet build-server shutdown >/dev/null || die "could not shut down build servers"
    push_package
    ;;
esac
