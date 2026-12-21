# EccentricWare.Web3.RPC

Allocation-free JSON-RPC 2.0 codec, interception pipeline and HTTP/WebSocket transport for EVM nodes, with fail-closed parsing of untrusted input.

This README is for working on the repository. The package's own README, shown on nuget.org, is [`src/EccentricWare.Web3.RPC/README.md`](src/EccentricWare.Web3.RPC/README.md): it covers usage, the consumer contract and the EF Core dependency warning.

## Status

Version 0.1.0 (phase P1) contains the request side of the codec: buffers and pooling, the envelope handle, ingest, the request parser with its limits, profiles and dialects, the error writers and the event hub. Method classification, EVM extraction, responses, forwarding, the pipeline and transports arrive in later phases. The API may still break before 1.0. Publishing to nuget.org stays blocked until `EccentricWare.Web3.DataTypes` ships without its EF Core dependency.

## Design specification

The design specification is maintained privately and is not part of this repository. The `§` references in code and comments point to its sections.

## Requirements

- .NET SDK 10.0.1xx. `global.json` asks for 10.0.100 with `rollForward: latestFeature`, so a machine with a newer feature band (10.0.2xx or later) would use that instead. CI installs and checks a 10.0.1xx SDK, because the analyzer set, including PublicApiAnalyzers 5.0.0, is verified on that band.
- For the scripts: bash, `jq`, `zip`, `unzip` and `sha256sum`. `scripts/fuzz.sh` also needs Linux, git and clang with libFuzzer.

## Build and test

```bash
dotnet build EccentricWare.Web3.RPC.slnx -c Release
dotnet test EccentricWare.Web3.RPC.slnx -c Release
```

Warnings are errors. Native AOT compatibility is checked by publishing the AOT smoke app, which parses, writes rejections and disposes through the native binary:

```bash
dotnet publish test/EccentricWare.Web3.RPC.AotSmoke -c Release -r linux-x64 -o artifacts/aot-smoke
artifacts/aot-smoke/EccentricWare.Web3.RPC.AotSmoke
```

## Projects

| Project | Purpose |
| --- | --- |
| `src/EccentricWare.Web3.RPC` | The library, the only packed project. |
| `test/EccentricWare.Web3.RPC.Tests` | MSTest suite. |
| `test/EccentricWare.Web3.RPC.FuzzTests` | SharpFuzz harnesses (`unescaper`, `request`); replays files when run on its own. |
| `test/EccentricWare.Web3.RPC.AotSmoke` | Native AOT smoke app. |
| `test/EccentricWare.Web3.RPC.ConsumerSmoke` | Consumes the packed `.nupkg`; used by the G6 dependency check. |
| `EccentricWare.Web3.RPC.Benchmarks` | BenchmarkDotNet benchmarks (tokeniser, parser, events and baselines). |
| `test/corpus/fuzz` | Committed fuzz seed corpora and dictionary. Byte-exact: `.gitattributes` disables line-ending conversion. |

## Benchmarks

```bash
dotnet run -c Release --project EccentricWare.Web3.RPC.Benchmarks -- --filter '*'
```

Narrow `--filter` to a class, for example `'*RequestParse*'`. Reports go to `artifacts/benchmarks`.

## Scripts

| Script | Purpose |
| --- | --- |
| `scripts/pack.sh` | Restore, build, test, then pack into `artifacts/packages`, with `ContinuousIntegrationBuild=true` so the DLL and PDB are deterministic (source paths map to `/_/`). |
| `scripts/check-dependencies.sh [--allow-known \| --strict]` | Checks the packed package and a consumer build for EF Core, `Microsoft.Extensions.*` and ASP.NET Core. With no option it reports and exits 0. `--allow-known` fails only on dependencies missing from `scripts/g6-known-violations.txt`. `--strict` fails on any. |
| `scripts/publish.sh --confirm <version>` | Local use. Without `NUGET_API_KEY` it does a dry run. With the key it runs the gates, then pushes to nuget.org if `<version>` matches the package. |
| `scripts/publish.sh --gates-only --confirm <version>` | Runs the licence, README and strict G6 gates and records the package hashes in `publish-gates.sha256`. Refuses if `NUGET_API_KEY` is set. |
| `scripts/publish.sh --push --confirm <version>` | Pushes only, and only if the recorded hashes match the package files. Needs `NUGET_API_KEY`. The release workflow runs this in a job that never builds. A version nuget.org already holds fails the push. |
| `scripts/replay-fuzz-seeds.sh` | Replays the committed seed corpora through the built harness (build in Release first). Fails on a property violation, a missing or empty seed folder, or a replay of fewer inputs than the folder holds. |
| `scripts/fuzz.sh <unescaper\|request> [--seconds N]` | Fuzzes one target under libFuzzer (Linux; default 60 s). Builds the pinned libfuzzer-dotnet driver, instruments the library and writes crash inputs to `artifacts/fuzz/findings/<target>/`. |
| `scripts/tests/run.sh` | Tests `publish.sh`, `check-dependencies.sh`, `replay-fuzz-seeds.sh` and the argument checks of `fuzz.sh` with stubs and fixtures. It never pushes, packs or fuzzes. |

## Continuous integration

`.github/workflows/ci.yml` builds, tests, runs the script tests, replays the fuzz seeds, packs, runs the G6 check (known violations allowed) and the Native AOT smoke on every pull request and push to `main`. A weekly schedule runs the long tokeniser differential and the libFuzzer runs. `.github/workflows/release.yml` runs the same gates plus the strict G6 gate on a `v*` tag, then pushes from a separate job that alone can obtain a push key (nuget.org Trusted Publishing).

## Releasing

`release.yml` runs on a `v*` tag. Its gates job builds, tests, packs and runs every gate without any secret: the licence gate, the README gate (it fails while the package README still holds the consumer-contract placeholder), the strict G6 gate, the script tests, the fuzz seed replay and the Native AOT smoke. A separate publish job then pushes the recorded package files. It authenticates with nuget.org Trusted Publishing: the job exchanges its GitHub OIDC token for an API key that lasts about an hour, so no long-lived key is stored anywhere. The tag must equal the package version (`<Version>` in `Directory.Build.props`), for example `v1.0.0` for `1.0.0`.

**Before the first release, set up both sides:**

1. Create the `production` environment (repository Settings, Environments). The publish job names it, and GitHub creates a missing environment on first use without any protection. Configure it with:
   - required reviewers, so every push to nuget.org waits for approval;
   - a deployment rule that allows only tags matching `v*`;
   - the `NUGET_USER` secret, stored in this environment only: your nuget.org username (profile name, not an email address). It is an identifier, not a credential.

   The OIDC token does not pin a ref, so the `v*` deployment rule and the required reviewers are the only gates on who can publish. Also add a tag ruleset (Settings, Rules) that restricts who can create `v*` tags.
2. Create a Trusted Publishing policy on nuget.org (username menu, Trusted Publishing) with repository owner `EccentricBlock`, repository `EccentricWare.Web3.RPC`, workflow file `release.yml` (file name only, no path) and environment `production`. Scope it to the package glob `EccentricWare.Web3.RPC`, and allow publishing new packages for the first release: a policy applies to every package its owner holds, so the glob keeps it narrow. For a private repository nuget.org first holds the policy active for 7 days, and a successful publish within that window makes it permanent.

A version nuget.org already holds is never skipped: the push fails with 409 Conflict. If the `.nupkg` push succeeds but the `.snupkg` push fails, re-running the release therefore fails too. Recover by downloading the run's `packages` artifact and pushing the symbols by hand, with a push-scoped API key you create on nuget.org for the occasion (the workflow's own key is not exposed):

```bash
dotnet nuget push EccentricWare.Web3.RPC.<version>.snupkg --api-key <key> --source https://api.nuget.org/v3/index.json
```

## Licence

GPL-3.0. See `LICENSE`.
