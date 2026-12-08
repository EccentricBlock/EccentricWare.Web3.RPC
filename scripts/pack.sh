#!/usr/bin/env bash
# Restore, build, test and pack EccentricWare.Web3.RPC (spec §16.4).
# Output: artifacts/packages/EccentricWare.Web3.RPC.<version>.nupkg and .snupkg
set -euo pipefail

repo_root="$(cd "$(dirname "${BASH_SOURCE[0]}")/.." && pwd)"
cd "$repo_root"

# No MSBuild worker node may outlive this script (a later publish step must not share a machine with one).
export MSBUILDDISABLENODEREUSE=1

solution="EccentricWare.Web3.RPC.slnx"
package_dir="artifacts/packages"

# Start clean so publish.sh and check-dependencies.sh see exactly one package.
rm -rf "$package_dir"

# Deterministic, CI-style output on every machine, not only when CI=true (Directory.Build.props): source paths in the
# PDBs map to /_/, so packing the same commit twice gives the same DLL and PDB.
ci_build=(-p:ContinuousIntegrationBuild=true)

dotnet restore "$solution"
dotnet build "$solution" -c Release --no-restore "${ci_build[@]}"
dotnet test "$solution" -c Release --no-build
dotnet pack src/EccentricWare.Web3.RPC -c Release --no-build -o "$package_dir" "${ci_build[@]}"

ls -1 "$package_dir"
