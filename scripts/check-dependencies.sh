#!/usr/bin/env bash
# G6 dependency check (spec §1.2 G6, §4.4, risk R5).
#
# By default it inspects the packed EccentricWare.Web3.RPC .nupkg in artifacts/packages, then
# restores and builds test/EccentricWare.Web3.RPC.ConsumerSmoke against that package and inspects
# the consumer's deps.json and runtimeconfig.json. G6 fails if any of them brings in EF Core,
# Microsoft.Extensions.* or ASP.NET Core.
#
# Usage: scripts/check-dependencies.sh [--strict | --allow-known [--allow-list FILE]]
#            [--nuspec FILE --deps-json FILE --runtimeconfig FILE]
#   (no mode)      Report mode: prints findings and exits 0 even when G6 fails.
#   --allow-known  Exits 1 unless every finding is listed in the allow-list
#                  (default scripts/g6-known-violations.txt; --allow-list replaces it).
#   --strict       Exits 1 on any finding.
#   --nuspec, --deps-json, --runtimeconfig
#                  Inspect these files instead of packing output (scripts/tests/run.sh uses this).
#                  Give all three or none.
# Every mode exits 2 on a setup error: a missing tool, no package, a failed consumer build,
# unreadable or malformed input, or a deps.json without EccentricWare.Web3.RPC/<version>.
set -euo pipefail

repo_root="$(cd "$(dirname "${BASH_SOURCE[0]}")/.." && pwd)"
package_dir="$repo_root/artifacts/packages"
consumer_project="$repo_root/test/EccentricWare.Web3.RPC.ConsumerSmoke"
consumer_name="EccentricWare.Web3.RPC.ConsumerSmoke"
consumer_out="$repo_root/artifacts/consumer-smoke"
consumer_log="$repo_root/artifacts/consumer-smoke.log"
allowlist="$repo_root/scripts/g6-known-violations.txt"
# Lower-case: NuGet package ids are case-insensitive.
forbidden_re='^(microsoft\.entityframeworkcore|microsoft\.extensions\.|microsoft\.aspnetcore)'

die() {
  echo "check-dependencies: $*" >&2
  exit 2
}

is_forbidden() {
  local id="${1,,}"
  [[ "$id" =~ $forbidden_re ]]
}

mode="report"
nuspec_file=""
deps_json=""
runtimeconfig=""
while (($#)); do
  case "$1" in
    --strict | --allow-known)
      [[ "$mode" == "report" ]] || die "give at most one of --strict and --allow-known"
      mode="${1#--}"
      shift
      ;;
    --nuspec | --deps-json | --runtimeconfig | --allow-list)
      [[ -n "${2:-}" ]] || die "$1 needs a file"
      case "$1" in
        --allow-list) allowlist="$2" ;;
        --nuspec) nuspec_file="$2" ;;
        --deps-json) deps_json="$2" ;;
        --runtimeconfig) runtimeconfig="$2" ;;
      esac
      shift 2
      ;;
    -h | --help)
      sed -n '2,20p' "$0"
      exit 0
      ;;
    *) die "unknown argument: $1" ;;
  esac
done

fixture_mode=false
if [[ -n "$nuspec_file$deps_json$runtimeconfig" ]]; then
  [[ -n "$nuspec_file" && -n "$deps_json" && -n "$runtimeconfig" ]] ||
    die "--nuspec, --deps-json and --runtimeconfig go together"
  fixture_mode=true
fi

command -v jq >/dev/null || die "jq is not installed"

if [[ "$fixture_mode" == true ]]; then
  [[ -r "$nuspec_file" ]] || die "cannot read $nuspec_file"
  nuspec="$(cat "$nuspec_file")"
  source_label="$nuspec_file"
else
  for tool in dotnet unzip; do
    command -v "$tool" >/dev/null || die "$tool is not installed"
  done
  shopt -s nullglob
  packages=("$package_dir"/EccentricWare.Web3.RPC.*.nupkg)
  shopt -u nullglob
  ((${#packages[@]} == 1)) ||
    die "expected one EccentricWare.Web3.RPC .nupkg in $package_dir, found ${#packages[@]}; run scripts/pack.sh first"
  nuspec="$(unzip -p "${packages[0]}" 'EccentricWare.Web3.RPC.nuspec')" || die "no .nuspec in ${packages[0]}"
  source_label="${packages[0]#"$repo_root"/}"
fi

[[ "$nuspec" == *"<id>EccentricWare.Web3.RPC</id>"* ]] || die "the .nuspec is not for EccentricWare.Web3.RPC"
version="$(sed -n 's:.*<version>\([^<]*\)</version>.*:\1:p' <<<"$nuspec" | head -n 1)"
[[ -n "$version" ]] || die "no <version> in the .nuspec"

echo "G6 dependency check ($mode mode)"
echo "Package: EccentricWare.Web3.RPC $version ($source_label)"

# Each finding is "<kind> <name>"; deps.json findings use the deps.json key "Name/Version".
findings=()

echo
echo "Packed .nuspec dependencies and framework references:"
nuspec_ids="$(sed -n -e 's:.*<dependency id="\([^"]*\)".*:\1:p' -e 's:.*<frameworkReference name="\([^"]*\)".*:\1:p' <<<"$nuspec")"
if [[ -z "$nuspec_ids" ]]; then
  echo "  (none)"
else
  while IFS= read -r id; do
    if is_forbidden "$id"; then
      echo "  FORBIDDEN $id"
      findings+=("nuspec $id")
    else
      echo "  ok        $id"
    fi
  done <<<"$nuspec_ids"
fi

if [[ "$fixture_mode" == false ]]; then
  echo
  echo "Consumer smoke: restoring and building against the local package..."
  mkdir -p "$repo_root/artifacts"
  rm -rf "$consumer_out"
  dotnet restore "$consumer_project" --force -p:RpcPackageVersion="$version" >"$consumer_log" 2>&1 ||
    die "consumer restore failed; see artifacts/consumer-smoke.log"
  dotnet build "$consumer_project" -c Release --no-restore -o "$consumer_out/bin" -p:RpcPackageVersion="$version" >>"$consumer_log" 2>&1 ||
    die "consumer build failed; see artifacts/consumer-smoke.log"
  dotnet "$consumer_out/bin/$consumer_name.dll" >>"$consumer_log" 2>&1 ||
    die "consumer smoke app failed; see artifacts/consumer-smoke.log"
  deps_json="$consumer_out/bin/$consumer_name.deps.json"
  runtimeconfig="$consumer_out/bin/$consumer_name.runtimeconfig.json"
fi

# jq -e also fails on an empty file, because it then produces no result.
jq -e 'type == "object" and (.libraries | type == "object") and (.targets | type == "object")' \
  "$deps_json" >/dev/null 2>&1 || die "malformed or empty deps.json: $deps_json"
jq -e '.runtimeOptions | type == "object"' "$runtimeconfig" >/dev/null 2>&1 ||
  die "malformed or empty runtimeconfig.json: $runtimeconfig"

consumer_packages="$(jq -r '.libraries | to_entries[] | select(.value.type == "package") | .key' "$deps_json" | sort)" ||
  die "cannot list packages in $deps_json"
grep -Fqx "EccentricWare.Web3.RPC/$version" <<<"$consumer_packages" ||
  die "deps.json has no EccentricWare.Web3.RPC/$version package entry: $deps_json"

echo "Consumer deps.json: $(wc -l <<<"$consumer_packages") packages"
while IFS= read -r entry; do
  name="${entry%%/*}"
  if is_forbidden "$name"; then
    parents="$(jq -r --arg n "$name" '.targets[] | to_entries[] | select((.value.dependencies // {}) | has($n)) | .key' "$deps_json" | sort -u | paste -sd, -)" ||
      die "cannot resolve dependants of $name in $deps_json"
    echo "  FORBIDDEN $entry (required by ${parents:-unknown})"
    findings+=("package $entry")
  else
    echo "  ok        $entry"
  fi
done <<<"$consumer_packages"

frameworks="$(jq -r '.runtimeOptions | (.frameworks // [.framework]) | .[] | select(. != null) | .name' "$runtimeconfig")" ||
  die "cannot list shared frameworks in $runtimeconfig"
echo "Consumer shared frameworks:"
while IFS= read -r name; do
  [[ -n "$name" ]] || continue
  if is_forbidden "$name"; then
    echo "  FORBIDDEN $name"
    findings+=("framework $name")
  else
    echo "  ok        $name"
  fi
done <<<"$frameworks"

echo
if ((${#findings[@]} == 0)); then
  echo "G6: PASS"
  exit 0
fi

echo "G6: FAIL, ${#findings[@]} forbidden dependencies (spec §4.4, risk R5)"

case "$mode" in
  strict)
    exit 1
    ;;
  allow-known)
    [[ -r "$allowlist" ]] || die "cannot read $allowlist"
    known="$(sed -e 's/#.*//' -e 's/[[:space:]]*$//' -e '/^$/d' "$allowlist")" || die "cannot read $allowlist"
    unknown=0
    for finding in "${findings[@]}"; do
      if [[ "$finding" == package\ * ]] && grep -Fqx "${finding#package }" <<<"$known"; then
        continue
      fi
      echo "  not on the known list: $finding"
      unknown=$((unknown + 1))
    done
    if ((unknown > 0)); then
      echo "Allow-known mode: $unknown new forbidden dependencies. Exiting 1."
      exit 1
    fi
    echo "Allow-known mode: every finding is on ${allowlist#"$repo_root"/}. Exiting 0."
    ;;
  report)
    echo "Report mode: exiting 0. Use --allow-known or --strict to fail."
    ;;
esac
