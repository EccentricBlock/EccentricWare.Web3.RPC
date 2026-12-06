# EccentricWare.Web3.RPC

Allocation-free JSON-RPC 2.0 codec, interception pipeline and HTTP/WebSocket transport for EVM nodes, with fail-closed parsing of untrusted input.

## Status

Version 0.1.0 (phase P1) contains the request side of the codec: buffers and pooling, the envelope handle, ingest, the request parser with its limits, profiles and dialects, the error writers and the event hub. Method classification, EVM extraction, responses, the pipeline and transports arrive in later phases. The API may still break before 1.0. Do not depend on it yet. Publishing to nuget.org stays blocked until `EccentricWare.Web3.DataTypes` ships without its EF Core dependency.

## Build and test

You need the .NET 10 SDK (see `global.json`).

```bash
dotnet build EccentricWare.Web3.RPC.slnx -c Release
dotnet test EccentricWare.Web3.RPC.slnx -c Release
```

## Scripts

| Script | Purpose |
| --- | --- |
| `scripts/pack.sh` | Restore, build, test, then pack into `artifacts/packages`. |
| `scripts/check-dependencies.sh [--allow-known \| --strict]` | Checks the packed package and a consumer build for EF Core, `Microsoft.Extensions.*` and ASP.NET Core. With no option it reports and exits 0. `--allow-known` fails only on dependencies missing from `scripts/g6-known-violations.txt`. `--strict` fails on any. |
| `scripts/publish.sh --confirm <version>` | Local use. Without `NUGET_API_KEY` it does a dry run. With the key it runs the gates, then pushes to nuget.org if `<version>` matches the package. |
| `scripts/publish.sh --gates-only --confirm <version>` | Runs the licence and strict G6 gates and records the package hashes in `publish-gates.sha256`. Refuses if `NUGET_API_KEY` is set. |
| `scripts/publish.sh --push --confirm <version>` | Pushes only, and only if the recorded hashes match the package files. Needs `NUGET_API_KEY`. The release workflow runs this in a job that never builds. |
| `scripts/tests/run.sh` | Tests `publish.sh` and `check-dependencies.sh` with stubs and fixtures. It never pushes or packs. |

## Licence

GPL-3.0. See `LICENSE`.
