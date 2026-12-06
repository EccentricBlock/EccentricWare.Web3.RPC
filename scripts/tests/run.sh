#!/usr/bin/env bash
# Tests for scripts/publish.sh, scripts/check-dependencies.sh and the argument checks of scripts/fuzz.sh. Plain bash; needs jq, zip, unzip
# and sha256sum, and Linux /proc for the key-visibility checks.
# Usage: scripts/tests/run.sh
#
# publish.sh runs against generated packages, with a stub `dotnet` first on PATH and a stub
# gate script, so nothing is ever pushed. check-dependencies.sh runs in fixture mode
# (--nuspec/--deps-json/--runtimeconfig), so nothing is packed, restored or built.
set -euo pipefail

here="$(cd "$(dirname "${BASH_SOURCE[0]}")" && pwd)"
repo_root="$(cd "$here/../.." && pwd)"
fixtures="$here/fixtures"
publish="$repo_root/scripts/publish.sh"
check="$repo_root/scripts/check-dependencies.sh"
fuzz="$repo_root/scripts/fuzz.sh"
fake_key="fake-key-for-tests-7c1d"

for tool in jq zip unzip sha256sum; do
  command -v "$tool" >/dev/null || {
    echo "run.sh: $tool is not installed" >&2
    exit 2
  }
done

work="$(mktemp -d)"
trap 'rm -rf "${work:?}"' EXIT

passed=0
failed=0
output=""
status=0

# run COMMAND...: captures combined output and exit status without tripping set -e.
run() {
  status=0
  output="$("$@" 2>&1)" || status=$?
}

check_result() {
  local name="$1" want_status="$2" want_text="$3"
  if [[ "$status" == "$want_status" && "$output" == *"$want_text"* ]]; then
    passed=$((passed + 1))
    echo "ok    $name"
  else
    failed=$((failed + 1))
    echo "FAIL  $name (exit $status, wanted $want_status and text '$want_text')"
    while IFS= read -r line; do echo "        $line"; done <<<"$output"
  fi
}

assert() {
  local name="$1"
  shift
  if "$@"; then
    passed=$((passed + 1))
    echo "ok    $name"
  else
    failed=$((failed + 1))
    echo "FAIL  $name"
  fi
}

# --- publish.sh fixtures -----------------------------------------------------------------

stubs="$work/stubs"
logs="$work/logs"
mkdir -p "$stubs" "$logs"

# Stub dotnet: logs each call, and flags a key in its environment or MSBuild node reuse.
cat >"$stubs/dotnet" <<'EOF'
#!/usr/bin/env bash
printf '%s\n' "$*" >>"$STUB_LOGS/dotnet.log"
if [[ -n "${NUGET_API_KEY+set}" ]]; then echo "ENV-HAS-KEY" >>"$STUB_LOGS/dotnet.log"; fi
if [[ "${MSBUILDDISABLENODEREUSE:-}" != 1 ]]; then echo "NODE-REUSE-ON" >>"$STUB_LOGS/dotnet.log"; fi
exit 0
EOF

# Stub gates: log their arguments, whether the key is in their own environment, and whether
# it is in the /proc/<pid>/environ of any ancestor. The key is written into the stub, so no
# variable carries it into the process tree.
cat >"$stubs/gate-pass" <<EOF
#!/usr/bin/env bash
key='$fake_key'
EOF
cat >>"$stubs/gate-pass" <<'EOF'
env_state=hidden
for name in $(compgen -e); do
  if [[ "${!name}" == *"$key"* ]]; then env_state="visible:$name"; fi
done
ancestors=hidden
pid=$PPID
while [[ "$pid" -gt 1 ]]; do
  if [[ -r "/proc/$pid/environ" ]] && tr '\0' '\n' <"/proc/$pid/environ" | grep -qF "$key"; then ancestors="visible:$pid"; fi
  pid="$(sed 's/.*) //' "/proc/$pid/stat" | awk '{print $2}')"
done
printf 'gate %s env=%s ancestors=%s nodereuse=%s\n' "$*" "$env_state" "$ancestors" "${MSBUILDDISABLENODEREUSE:-unset}" >>"$STUB_LOGS/gate.log"
exit 0
EOF
sed 's/^exit 0$/exit 1/' "$stubs/gate-pass" >"$stubs/gate-fail"
# A gate that passes but appends a byte to the file named by STUB_TAMPER.
# shellcheck disable=SC2016 # $STUB_TAMPER must expand inside the stub, not here.
sed 's|^exit 0$|echo x >>"$STUB_TAMPER"; exit 0|' "$stubs/gate-pass" >"$stubs/gate-tamper"
chmod +x "$stubs/dotnet" "$stubs/gate-pass" "$stubs/gate-fail" "$stubs/gate-tamper"

make_package() {
  local dir="$1" version="$2" with_licence="$3" with_symbols="$4" src="$work/src-$RANDOM"
  mkdir -p "$dir" "$src"
  printf '<?xml version="1.0"?>\n<package><metadata><id>EccentricWare.Web3.RPC</id><version>%s</version></metadata></package>\n' \
    "$version" >"$src/EccentricWare.Web3.RPC.nuspec"
  echo "licence text" >"$src/LICENSE"
  local files=("$src/EccentricWare.Web3.RPC.nuspec")
  [[ "$with_licence" == yes ]] && files+=("$src/LICENSE")
  zip -q -j "$dir/EccentricWare.Web3.RPC.$version.nupkg" "${files[@]}"
  [[ "$with_symbols" == yes ]] && zip -q -j "$dir/EccentricWare.Web3.RPC.$version.snupkg" "$src/EccentricWare.Web3.RPC.nuspec"
  return 0
}

make_package "$work/pkg-ok" 1.2.3 yes yes
make_package "$work/pkg-no-licence" 1.2.3 no yes
make_package "$work/pkg-no-symbols" 1.2.3 yes no
make_package "$work/pkg-two" 1.2.3 yes yes
make_package "$work/pkg-two" 1.2.4 yes yes
mkdir -p "$work/pkg-empty"

# fresh_package NAME: a private copy of pkg-ok, so gate records never leak between tests.
fresh_package() {
  cp -r "$work/pkg-ok" "$work/$1"
  echo "$work/$1"
}

clear_logs() {
  rm -f "${logs:?}"/*.log
}

# publish_with KEY PACKAGE_DIR GATE ARGS...: KEY "-" means NUGET_API_KEY is unset.
# CI and GITHUB_REF are cleared so the test hooks work when CI runs this on a release tag.
publish_with() {
  local key="$1" dir="$2" gate="$3"
  shift 3
  clear_logs
  (
    unset CI GITHUB_REF
    if [[ "$key" == "-" ]]; then unset NUGET_API_KEY; else export NUGET_API_KEY="$key"; fi
    STUB_LOGS="$logs" PUBLISH_PACKAGE_DIR="$dir" PUBLISH_CHECK_DEPENDENCIES="$stubs/$gate" \
      PATH="$stubs:$PATH" "$publish" "$@"
  )
}

push_line() { echo "nuget push $1/EccentricWare.Web3.RPC.1.2.3.nupkg --api-key $fake_key --source https://api.nuget.org/v3/index.json --skip-duplicate"; }
dotnet_not_called() { [[ ! -f "$logs/dotnet.log" ]]; }
gate_not_called() { [[ ! -f "$logs/gate.log" ]]; }
key_not_printed() { [[ "$output" != *"$fake_key"* ]]; }
dotnet_log_is() { [[ -f "$logs/dotnet.log" && "$(cat "$logs/dotnet.log")" == "$1" ]]; }
gate_log_is() { [[ -f "$logs/gate.log" && "$(cat "$logs/gate.log")" == "$1" ]]; }
# gate_log_brackets PREFIX SUFFIX: the gate log starts with PREFIX and ends with SUFFIX.
gate_log_brackets() {
  local log
  [[ -f "$logs/gate.log" ]] && log="$(cat "$logs/gate.log")" && [[ "$log" == "$1"* && "$log" == *"$2" ]]
}
no_marker() { [[ ! -e "$1/publish-gates.sha256" ]]; }
marker_matches() {
  [[ "$(cat "$1/publish-gates.sha256")" == "$(cd "$1" && sha256sum -- EccentricWare.Web3.RPC.1.2.3.nupkg EccentricWare.Web3.RPC.1.2.3.snupkg)" ]]
}

echo "publish.sh (default mode)"

run publish_with - "$work/pkg-ok" gate-pass
check_result "dry run without key or --confirm" 0 "Dry run"
assert "  dotnet not called" dotnet_not_called

run publish_with - "$work/pkg-ok" gate-pass --confirm 1.2.3
check_result "dry run without key" 0 "Dry run"
assert "  dotnet not called" dotnet_not_called

run publish_with "$fake_key" "$work/pkg-ok" gate-pass
check_result "dry run without --confirm" 0 "Dry run"
assert "  dotnet not called" dotnet_not_called
assert "  dry run never prints the key" key_not_printed

run publish_with "$fake_key" "$work/pkg-ok" gate-pass --confirm 9.9.9
check_result "refuses a version mismatch" 1 "does not match package version 1.2.3"
assert "  dotnet not called" dotnet_not_called

run publish_with "$fake_key" "$work/pkg-ok" gate-pass --confirm
check_result "refuses --confirm without a value" 1 "--confirm needs a version"

run publish_with "$fake_key" "$work/pkg-ok" gate-pass --confirm ""
check_result "refuses an empty --confirm" 1 "--confirm needs a version"

run publish_with - "$work/pkg-no-symbols" gate-pass
check_result "refuses a missing .snupkg (dry run)" 1 "is missing"

run publish_with "$fake_key" "$work/pkg-no-symbols" gate-pass --confirm 1.2.3
check_result "refuses a missing .snupkg (with key)" 1 "is missing"
assert "  dotnet not called" dotnet_not_called

run publish_with "$fake_key" "$work/pkg-empty" gate-pass --confirm 1.2.3
check_result "refuses when there is no package" 1 "found 0"

run publish_with "$fake_key" "$work/pkg-two" gate-pass --confirm 1.2.3
check_result "refuses when there are two packages" 1 "found 2"

run publish_with "$fake_key" "$work/pkg-ok" gate-pass --bogus
check_result "refuses an unknown argument" 1 "unknown argument"

run publish_with "$fake_key" "$work/pkg-ok" gate-pass --gates-only --push --confirm 1.2.3
check_result "refuses --gates-only with --push" 1 "at most one"

run publish_with "$fake_key" "$work/pkg-no-licence" gate-pass --confirm 1.2.3
check_result "licence gate blocks a package without LICENSE" 1 "licence gate failed"
assert "  dotnet not called" dotnet_not_called

dir="$(fresh_package pkg-default-gate-fail)"
run publish_with "$fake_key" "$dir" gate-fail --confirm 1.2.3
check_result "G6 gate failure blocks the push" 1 "G6 gate failed"
assert "  dotnet not called" dotnet_not_called
assert "  no gate record" no_marker "$dir"

# Default mode keeps the key in its own process, so an ancestor's /proc environ may show it.
# That is the documented limitation; only the gate's own environment is asserted here.
dir="$(fresh_package pkg-default-ok)"
run publish_with "$fake_key" "$dir" gate-pass --confirm 1.2.3
check_result "pushes when key, --confirm and gates agree" 0 "Gates passed"
assert "  gate: strict, key not in its environment, node reuse off" \
  gate_log_brackets "gate --strict env=hidden ancestors=" " nodereuse=1"
assert "  build servers shut down before the push; no key in dotnet's environment" \
  dotnet_log_is "build-server shutdown"$'\n'"$(push_line "$dir")"

echo
echo "publish.sh --gates-only and --push"

dir="$(fresh_package pkg-split)"
run publish_with "$fake_key" "$dir" gate-pass --gates-only --confirm 1.2.3
check_result "--gates-only refuses when NUGET_API_KEY is set" 1 "must run without NUGET_API_KEY"
assert "  gate never ran" gate_not_called
assert "  no gate record" no_marker "$dir"

run publish_with - "$dir" gate-pass --gates-only
check_result "--gates-only needs --confirm" 1 "--gates-only needs --confirm"

run publish_with - "$dir" gate-pass --gates-only --confirm 1.2.4
check_result "--gates-only refuses a version mismatch" 1 "does not match package version 1.2.3"
assert "  gate never ran" gate_not_called

echo "stale" >"$dir/publish-gates.sha256"
run publish_with - "$dir" gate-fail --gates-only --confirm 1.2.3
check_result "--gates-only gate failure" 1 "G6 gate failed"
assert "  stale gate record removed" no_marker "$dir"

run publish_with - "$dir" gate-pass --gates-only --confirm 1.2.3
check_result "--gates-only passes" 0 "Gates passed"
assert "  gate: strict, no key in its or any ancestor's environment, node reuse off" \
  gate_log_is "gate --strict env=hidden ancestors=hidden nodereuse=1"
assert "  dotnet not called" dotnet_not_called
assert "  gate record holds the package hashes" marker_matches "$dir"

run publish_with - "$dir" gate-pass --push --confirm 1.2.3
check_result "--push needs the key" 1 "--push needs NUGET_API_KEY"

run publish_with "$fake_key" "$dir" gate-pass --push
check_result "--push needs --confirm" 1 "--push needs --confirm"

run publish_with "$fake_key" "$dir" gate-pass --push --confirm 1.2.3
check_result "--push after --gates-only pushes" 0 ""
assert "  gate not run again" gate_not_called
assert "  only dotnet nuget push runs (no restore, build or build-server), key not in its environment" \
  dotnet_log_is "$(push_line "$dir")"

dir="$(fresh_package pkg-gates-tampered)"
STUB_TAMPER="$dir/EccentricWare.Web3.RPC.1.2.3.nupkg" run publish_with - "$dir" gate-tamper --gates-only --confirm 1.2.3
check_result "--gates-only refuses when the gate changes the .nupkg" 1 "changed while the gates ran"
assert "  no gate record" no_marker "$dir"

dir="$(fresh_package pkg-default-tampered)"
STUB_TAMPER="$dir/EccentricWare.Web3.RPC.1.2.3.nupkg" run publish_with "$fake_key" "$dir" gate-tamper --confirm 1.2.3
check_result "default mode refuses when the gate changes the .nupkg" 1 "changed while the gates ran"
assert "  dotnet not called" dotnet_not_called
assert "  no gate record" no_marker "$dir"

dir="$(fresh_package pkg-push-no-record)"
run publish_with "$fake_key" "$dir" gate-pass --push --confirm 1.2.3
check_result "--push refuses without a gate record" 1 "no gate record"
assert "  dotnet not called" dotnet_not_called

dir="$(fresh_package pkg-push-changed)"
run publish_with - "$dir" gate-pass --gates-only --confirm 1.2.3
echo "tampered" >>"$dir/EccentricWare.Web3.RPC.1.2.3.snupkg"
run publish_with "$fake_key" "$dir" gate-pass --push --confirm 1.2.3
check_result "--push refuses when a package file changed after the gates" 1 "hash mismatch"
assert "  dotnet not called" dotnet_not_called

dir="$(fresh_package pkg-push-forged)"
printf '%064d  EccentricWare.Web3.RPC.1.2.3.nupkg\n%064d  EccentricWare.Web3.RPC.1.2.3.snupkg\n' 0 0 >"$dir/publish-gates.sha256"
run publish_with "$fake_key" "$dir" gate-pass --push --confirm 1.2.3
check_result "--push refuses a gate record with the wrong hashes" 1 "hash mismatch"
assert "  dotnet not called" dotnet_not_called

echo
echo "publish.sh test hooks"

run publish_with - "$work/pkg-ok" gate-pass
check_result "a test hook prints a warning" 0 "warning: test hook PUBLISH_PACKAGE_DIR"

run_release_hook() {
  clear_logs
  (
    unset PUBLISH_PACKAGE_DIR NUGET_API_KEY
    CI=true GITHUB_REF=refs/tags/v1.2.3 STUB_LOGS="$logs" PUBLISH_CHECK_DEPENDENCIES="$stubs/gate-pass" \
      PATH="$stubs:$PATH" "$publish" --gates-only --confirm 1.2.3
  )
}
run run_release_hook
check_result "test hooks are refused in a release run" 1 "not allowed in a release run"
assert "  gate never ran" gate_not_called

# --- check-dependencies.sh fixtures ------------------------------------------------------

deps_real="$fixtures/consumer-datatypes-2.1.0.deps.json"
jq '.libraries |= with_entries(select(.key | test("^Microsoft\\.(EntityFrameworkCore|Extensions\\.)") | not))' \
  "$deps_real" >"$work/clean.deps.json"
jq '.libraries["Microsoft.Extensions.Http/10.0.15"] = {"type": "package", "serviceable": true}' \
  "$deps_real" >"$work/new-forbidden.deps.json"
jq '.libraries |= with_entries(if .key == "Microsoft.EntityFrameworkCore/10.0.15" then .key = "Microsoft.EntityFrameworkCore/10.0.16" else . end)' \
  "$deps_real" >"$work/version-drift.deps.json"
jq 'del(.libraries["EccentricWare.Web3.RPC/0.0.1"])' "$deps_real" >"$work/missing-library.deps.json"
jq '.libraries |= with_entries(if .key == "EccentricWare.Web3.RPC/0.0.1" then .key = "EccentricWare.Web3.RPC/0.0.2" else . end)' \
  "$deps_real" >"$work/wrong-library-version.deps.json"

# check_with NUSPEC DEPS RUNTIMECONFIG ARGS...
check_with() {
  local nuspec="$1" deps="$2" runtimeconfig="$3"
  shift 3
  "$check" --nuspec "$nuspec" --deps-json "$deps" --runtimeconfig "$runtimeconfig" --allow-list "$fixtures/g6-known-violations.txt" "$@"
}

nuspec_ok="$fixtures/package.nuspec"
nuspec_bad="$fixtures/package-forbidden-dependency.nuspec"
rc_ok="$fixtures/consumer.runtimeconfig.json"
rc_aspnet="$fixtures/consumer-aspnetcore.runtimeconfig.json"

echo
echo "check-dependencies.sh"

for mode in "" --allow-known --strict; do
  run check_with "$nuspec_ok" "$work/clean.deps.json" "$rc_ok" ${mode:+"$mode"}
  check_result "clean fixture passes (${mode:-report})" 0 "G6: PASS"
done

run check_with "$nuspec_ok" "$deps_real" "$rc_ok"
check_result "DataTypes 2.1.0 chain: report mode exits 0" 0 "G6: FAIL, 10 forbidden"
run check_with "$nuspec_ok" "$deps_real" "$rc_ok" --allow-known
check_result "DataTypes 2.1.0 chain: allow-known exits 0" 0 "every finding is on"
run check_with "$nuspec_ok" "$deps_real" "$rc_ok" --strict
check_result "DataTypes 2.1.0 chain: strict exits 1" 1 "G6: FAIL, 10 forbidden"

# --allow-list must replace the default list: one entry fewer turns allow-known into a failure.
grep -v '^Microsoft.Extensions.Primitives/' "$fixtures/g6-known-violations.txt" >"$work/allow-list-short.txt"
run "$check" --nuspec "$nuspec_ok" --deps-json "$deps_real" --runtimeconfig "$rc_ok" \
  --allow-known --allow-list "$work/allow-list-short.txt"
check_result "--allow-list replaces the default list" 1 "not on the known list: package Microsoft.Extensions.Primitives/10.0.15"
: >"$work/allow-list-empty.txt"
run "$check" --nuspec "$nuspec_ok" --deps-json "$deps_real" --runtimeconfig "$rc_ok" \
  --allow-known --allow-list "$work/allow-list-empty.txt"
check_result "an empty --allow-list allows nothing" 1 "10 new forbidden dependencies"

run check_with "$nuspec_ok" "$work/new-forbidden.deps.json" "$rc_ok" --allow-known
check_result "new forbidden package fails allow-known" 1 "not on the known list: package Microsoft.Extensions.Http/10.0.15"
run check_with "$nuspec_ok" "$work/new-forbidden.deps.json" "$rc_ok"
check_result "new forbidden package is reported in report mode" 0 "FORBIDDEN Microsoft.Extensions.Http/10.0.15"

run check_with "$nuspec_ok" "$work/version-drift.deps.json" "$rc_ok" --allow-known
check_result "known package at a new version fails allow-known" 1 "Microsoft.EntityFrameworkCore/10.0.16"

run check_with "$nuspec_bad" "$work/clean.deps.json" "$rc_ok" --allow-known
check_result "forbidden .nuspec dependency fails allow-known" 1 "not on the known list: nuspec Microsoft.Extensions.Logging"
run check_with "$nuspec_bad" "$work/clean.deps.json" "$rc_ok" --strict
check_result "forbidden .nuspec dependency fails strict" 1 "FORBIDDEN Microsoft.Extensions.Logging"

run check_with "$nuspec_ok" "$work/clean.deps.json" "$rc_aspnet" --allow-known
check_result "ASP.NET Core shared framework fails allow-known" 1 "not on the known list: framework Microsoft.AspNetCore.App"

for mode in "" --allow-known --strict; do
  run check_with "$nuspec_ok" "$fixtures/malformed.deps.json" "$rc_ok" ${mode:+"$mode"}
  check_result "malformed deps.json is a setup error (${mode:-report})" 2 "malformed or empty deps.json"
  run check_with "$nuspec_ok" "$fixtures/empty.deps.json" "$rc_ok" ${mode:+"$mode"}
  check_result "empty deps.json is a setup error (${mode:-report})" 2 "malformed or empty deps.json"
  run check_with "$nuspec_ok" "$work/missing-library.deps.json" "$rc_ok" ${mode:+"$mode"}
  check_result "missing library entry is a setup error (${mode:-report})" 2 "no EccentricWare.Web3.RPC/0.0.1"
done

run check_with "$nuspec_ok" "$work/wrong-library-version.deps.json" "$rc_ok"
check_result "library at another version is a setup error" 2 "no EccentricWare.Web3.RPC/0.0.1"
run check_with "$nuspec_ok" "$work/clean.deps.json" "$fixtures/empty.deps.json"
check_result "empty runtimeconfig.json is a setup error" 2 "malformed or empty runtimeconfig.json"
run check_with "$nuspec_ok" "$work/missing.deps.json" "$rc_ok"
check_result "missing deps.json is a setup error" 2 "malformed or empty deps.json"
run "$check" --nuspec "$nuspec_ok" --deps-json "$deps_real"
check_result "partial fixture arguments are a setup error" 2 "go together"
run check_with "$nuspec_ok" "$deps_real" "$rc_ok" --strict --allow-known
check_result "two modes are a setup error" 2 "at most one"

# --- fuzz.sh argument checks -------------------------------------------------------------
# Each case fails before anything is fetched, built or published.

run "$fuzz"
check_result "fuzz.sh without a target prints usage" 2 "Usage: scripts/fuzz.sh"
run "$fuzz" parser
check_result "fuzz.sh rejects an unknown target" 2 "unknown target 'parser'"
for value in 0 -5 abc 1.5; do
  run "$fuzz" request --seconds "$value"
  check_result "fuzz.sh rejects --seconds $value" 2 "--seconds must be a positive integer"
done
run "$fuzz" request --seconds
check_result "fuzz.sh rejects --seconds without a value" 2 "--seconds needs a value"
run "$fuzz" unescaper --corpus
check_result "fuzz.sh rejects --corpus without a value" 2 "--corpus needs a directory"
run "$fuzz" unescaper --jobs 4
check_result "fuzz.sh rejects an unknown option" 2 "unknown option '--jobs'"
# Not `env CC=...`: some machines shadow env with a PATH shim.
run bash -c 'CC=/nonexistent/clang "$0" unescaper --seconds 1' "$fuzz"
check_result "fuzz.sh reports a missing compiler" 2 "/nonexistent/clang is not installed"

echo
echo "$passed passed, $failed failed"
((failed == 0))
