# Maintenance

How to build, test, benchmark, package and release EccentricWare.Web3.RPC. It is for human maintainers and for LLM agents that change the repository. Commands run from the repository root. Facts were checked against `scripts/*.sh`, `.github/workflows/*.yml` and the project files at version 0.1.0.

Related documents:

- [maintenance/development.md](maintenance/development.md): toolchain detail, test layout and conventions, allocation tests, fuzzing, benchmark classes, contribution rules and how to change behaviour safely.
- [implementation-context.md](implementation-context.md): current status, phase plan, decisions in force and known risks.
- [design-spec.md](design-spec.md): the governing design specification. `§` references in code and comments point to its sections.
- [tools/README.md](tools/README.md): the public API index generator.

## Requirements

- .NET SDK 10.0.1xx. `global.json` asks for 10.0.100 with `rollForward: latestFeature`, so a machine with a newer feature band (10.0.2xx or later) would use that instead. CI installs and checks a 10.0.1xx SDK, because the analyzer set, including PublicApiAnalyzers 5.0.0, is verified on that band.
- For the scripts: bash, `jq`, `zip`, `unzip` and `sha256sum`. `scripts/fuzz.sh` also needs Linux, git and clang with libFuzzer (`CC`, default `clang`; CI uses `clang-18` plus `libclang-rt-18-dev`).
- Docker is optional. It runs the linters, which CI does not run (see [maintenance/development.md](maintenance/development.md#toolchain)).

## Build and test

```bash
dotnet build EccentricWare.Web3.RPC.slnx -c Release
dotnet test EccentricWare.Web3.RPC.slnx -c Release
```

Warnings are errors. Native AOT compatibility is checked by publishing the AOT smoke app, which parses, writes rejections and disposes through the native binary. The app exits 1 on any failure:

```bash
dotnet publish test/EccentricWare.Web3.RPC.AotSmoke -c Release -r linux-x64 -o artifacts/aot-smoke
artifacts/aot-smoke/EccentricWare.Web3.RPC.AotSmoke
```

Use Release to judge pass or fail. CI also runs the suite in Debug so that `Debug.Assert` invariants run; see [maintenance/development.md](maintenance/development.md#debug-and-release).

## Projects

| Project | Purpose |
| --- | --- |
| `src/EccentricWare.Web3.RPC` | The library, the only packed project. |
| `test/EccentricWare.Web3.RPC.Tests` | MSTest suite. |
| `test/EccentricWare.Web3.RPC.FuzzTests` | SharpFuzz harnesses (`unescaper`, `request`); replays files when run on its own. |
| `test/EccentricWare.Web3.RPC.AotSmoke` | Native AOT smoke app. |
| `test/EccentricWare.Web3.RPC.ConsumerSmoke` | Consumes the packed `.nupkg` from `artifacts/packages` like an outside consumer; used by the G6 dependency check. Not in the `.slnx`, because it restores from a packed package. |
| `bench/EccentricWare.Web3.RPC.Benchmarks` | BenchmarkDotNet benchmarks (tokeniser, parser, events, pools and baselines). |
| `test/corpus/fuzz` | Committed fuzz seed corpora and dictionary. Byte-exact: `.gitattributes` disables line-ending conversion. |

Other folders: `scripts/` (below), `.github/workflows/` (CI and release), `docs/` (this documentation), `artifacts/` (git-ignored build, package, benchmark and fuzz output) and `.config/dotnet-tools.json` (the `sharpfuzz` tool used by `scripts/fuzz.sh`).

## Code map

Folders under `src/EccentricWare.Web3.RPC/` follow spec §4.2. Namespaces follow folders, except `Core/`, which holds the root namespace `EccentricWare.Web3.RPC`.

| Concern | Folder | Start with |
| --- | --- | --- |
| Envelope, message model, statuses, flags, shared options | `Core/` | `RpcEnvelope`, `RpcMessage`, `RpcParseStatus`, `RpcOptions`, `RpcFlagSets` |
| Request parsing: profiles, dialects, limits, tokeniser, walk | `Parsing/` | `RpcParser`, `RpcProfile`, `RpcParserLimits` |
| Body ingest: spans, sequences, streams, timeouts | `Ingest/` | `RpcIngestOptions`, `RpcPayloadReader` |
| Pooling, budget, arena, pooled envelope state | `Buffers/` | `RpcBufferPool`, `PooledBufferWriter`, `EnvelopeState`, `BoundedObjectPool`, `SmallBufferPool`, `LargeBufferPool` |
| Error responses, batch framing, error codes | `Writing/` | `RpcErrorWriter`, `RpcBatchWriter`, `RpcErrorMapping` |
| Events and diagnostics | `Diagnostics/` | `RpcEventHub`, `IRpcEventSink`, `RpcEvent`, `RpcEventId` |
| Extracted fields and decoded facts (filled from P3) | `Fields/` | `RpcField`, `RpcFieldId`, `RpcFact` |
| Method registry and classification (populated from P2) | `Methods/` | `RpcMethodRegistryBuilder`, `RpcMethodFlags` |
| EVM extraction, raw transactions, typed data, result views (P3 to P5) | `Evm/` | `EvmLimits`; status enums only |
| Forwarding and batch merging (P5) | `Proxy/` | enums only |
| Interception pipeline (P5, P6) | `Pipeline/` | enum only |
| Response correlation (P5) | `Correlation/` | enum only |
| HTTP (P6) and WebSocket (P7) transports | `Transport/`, `Transport/WebSockets/` | enums only |
| Solana (reserved) | `Solana/` | `SolanaFieldIds` |
| Public API baseline | `PublicAPI.Unshipped.txt` (and `PublicAPI.Shipped.txt`) | checked by the PublicApiAnalyzers on build |

Internal types you meet when you change parsing, pooling or writing behaviour:

| Type | Role |
| --- | --- |
| `Ingest/RpcPayloadReader` | Turns a span, sequence, borrowed memory or stream into a pooled `EnvelopeState` holding the payload, or an ingest status. |
| `Ingest/StreamReadOperation` | Progressive body-stream read and the `IValueTaskSource` behind `ParseRequestAsync`: buffer growth, deadline and data-rate checks. |
| `Parsing/JsonTokenizer` | Non-throwing RFC 8259 tokeniser over one contiguous buffer; validates every byte it passes and tracks depth. Every read site uses it. |
| `Parsing/RpcRequestWalk`, `MessageWalk`, `RequestWalkScratch` | The request walk (§6.1): BOM, UTF-8 check, one tokeniser pass, duplicates at every depth, limits, profile and batch rules; per-message state; reusable walk storage on a pooled state. |
| `Buffers/EnvelopeState` | Pooled state behind `RpcEnvelope`: payload, arena, message, field, fact and error tables, the generation counter and the state lease; a finaliser recovers leaked buffers. |
| `Buffers/RpcArena` | Per-envelope space for derived bytes such as unescaped strings, addressed above the payload; pooled chunks that never move. |
| `Parsing/DuplicateKeySet`, `JsonKeyMatcher`, `GoFold`, `JsonUnescaper` | Duplicate member names after unescaping and Go folding; known-key matching (exact, then folded); Go `encoding/json` key folding limited to ASCII targets; JSON string unescaping without throwing or allocating. |
| `Parsing/BatchIds` | Finds equal exposed ids in a batch (§10.3 equivalence). |
| `Parsing/RpcParseEvents` | Emits the parse events (1001 to 1006 and 2001) once per payload or message, after the walk. |
| `Writing/RpcJsonOutput` | Byte-level writer helpers: output reservation, id-token validation, string escaping, error-object encoding. |

[tools/public-api-index.tsv](tools/public-api-index.tsv) lists every public symbol with its file and line; see [tools/README.md](tools/README.md) to regenerate it.

## Benchmarks

```bash
dotnet run -c Release --project bench/EccentricWare.Web3.RPC.Benchmarks -- --filter '*'
```

Narrow `--filter` to a class, for example `'*RequestParse*'`; `-- --list flat` lists every benchmark. Reports go to `artifacts/benchmarks` (`--artifacts` overrides). Close fuzzers and other heavy work first and record the machine load. The suites, their jobs and the measured baselines are described in [maintenance/development.md](maintenance/development.md#benchmarks); the stored results are in [benchmarks/](benchmarks/).

## Scripts

| Script | Purpose |
| --- | --- |
| `scripts/pack.sh` | Deletes `artifacts/packages`, then restores, builds, tests and packs `.nupkg` plus `.snupkg` into `artifacts/packages`. It sets `ContinuousIntegrationBuild=true` so the DLL and PDB are deterministic (source paths map to `/_/`) and `MSBUILDDISABLENODEREUSE=1`. |
| `scripts/check-dependencies.sh [--allow-known \| --strict]` | G6 check. Inspects the packed `.nuspec`, then restores and builds ConsumerSmoke against the package and inspects its `deps.json` and `runtimeconfig.json` for EF Core, `Microsoft.Extensions.*` and ASP.NET Core. With no option it reports and exits 0. `--allow-known` fails only on dependencies missing from `scripts/g6-known-violations.txt` (`--allow-list FILE` replaces that list). `--strict` fails on any. Exit 2 means a setup error. |
| `scripts/publish.sh --confirm <version>` | Local use. Without `NUGET_API_KEY` it does a dry run (exit 0). With the key it runs the gates, shuts down build servers, then pushes to nuget.org if `<version>` matches the package. |
| `scripts/publish.sh --gates-only --confirm <version>` | Runs the licence gate (the package must carry `LICENSE`), the README gate and the G6 gate (known violations only, as in CI), and records the package hashes in `publish-gates.sha256` beside the packages. Refuses if `NUGET_API_KEY` is set. |
| `scripts/publish.sh --push --confirm <version>` | Pushes only, and only if the recorded hashes match the package files. Needs `NUGET_API_KEY`. The release workflow runs this in a job that never builds. A version nuget.org already holds fails the push (no `--skip-duplicate`). |
| `scripts/replay-fuzz-seeds.sh [--harness F] [--corpus D]` | Replays the committed seed corpora through the built Release harness (build in Release first; exit 2 means no harness). Fails on a property violation, a missing or empty seed folder, or a replay of fewer inputs than the folder holds. |
| `scripts/fuzz.sh <unescaper\|request> [--seconds N] [--corpus DIR] [-- libFuzzer flags]` | Fuzzes one target under libFuzzer (Linux; default 60 s). Builds the pinned libfuzzer-dotnet driver, instruments the library and writes crash inputs to `artifacts/fuzz/findings/<target>/`. See [maintenance/development.md](maintenance/development.md#fuzzing). |
| `scripts/tests/run.sh` | Tests `publish.sh`, `check-dependencies.sh`, `replay-fuzz-seeds.sh` and the argument checks of `fuzz.sh` with stubs and fixtures. It never pushes, packs or fuzzes. |

Details that matter when you change the scripts:

- `publish.sh` checks `--confirm` against the `.nupkg` version in every mode and needs the `.snupkg`. `--gates-only` and `--push` need `--confirm`.
- README gate: the packed package `README.md` (`src/EccentricWare.Web3.RPC/README.md`) must exist and must not contain `CONSUMER-CONTRACT-PLACEHOLDER`.
- `publish.sh` unsets `NUGET_API_KEY` for itself and passes it only to `dotnet nuget push`. Its test hooks (`PUBLISH_PACKAGE_DIR`, `PUBLISH_CHECK_DEPENDENCIES`) print a warning and are refused in a release run (`CI=true` with `GITHUB_REF` under `refs/tags/`).
- `scripts/g6-known-violations.txt` lists the 10 packages that `EccentricWare.Web3.DataTypes` 2.1.0 pulls in through EF Core 10.0.15 (`Microsoft.EntityFrameworkCore*`, `Microsoft.Extensions.*`). While DataTypes keeps that dependency (risk R5, spec §4.4), strict G6 would fail. The maintainer waived the strict gate on 2026-12-22, so CI and the release gate (`publish.sh --gates-only`) both run `check-dependencies.sh --allow-known`: these 10 packages at these exact versions pass, and any other forbidden dependency, or a version change in one of them, still blocks the release. The package README warns consumers that EF Core arrives transitively. When DataTypes ships without EF Core, delete the list and switch the `ci.yml` G6 step and `publish.sh` to `--strict`. `scripts/tests/run.sh` uses its own fixture copy, so deleting the list does not break the script tests.
- `scripts/fixtures/go-call-object-keys/main.go` regenerates the Go key-matching fixture used by the `Strings` tests (not run in CI).
- Run `scripts/tests/run.sh` after any change to a script or workflow, and the shellcheck and actionlint commands in [maintenance/development.md](maintenance/development.md#toolchain).

## Continuous integration

`.github/workflows/ci.yml` runs on every pull request and every push to `main`, on manual dispatch, and on a weekly schedule (Monday 03:00 UTC).

| Job | Runs on | What it does |
| --- | --- | --- |
| `build-test-pack` | PR, push, manual | Restore; Release build with warnings as errors; Release tests; script tests (`scripts/tests/run.sh`); fuzz seed replay; pack; consumer smoke and G6 check with `--allow-known`. |
| `debug-test` | PR, push, manual | Debug build and the full suite with `EW_RPC_ALLOCATION_ASSERTS=off`, so `Debug.Assert` invariants run in every test. |
| `aot-smoke` | PR, push, manual | Publishes the AOT smoke app for `linux-x64` and runs it. |
| `tokeniser-differential` | schedule, manual | The 10^6-input differential against `Utf8JsonReader` (category `LongDifferential`, about a minute). |
| `fuzz` | schedule, manual | libFuzzer: `unescaper` for 600 s and `request` for 1,800 s. Uploads findings as `fuzz-findings-<target>` for 30 days. |
| `differential` | schedule | Placeholder until the differential harness arrives in P3 (spec §17.4). It runs nothing. |

Every job that runs `dotnet` installs `10.0.1xx` with `actions/setup-dotnet` into an empty `DOTNET_INSTALL_DIR`, then a "Check SDK band" step fails unless `dotnet --version` starts with `10.0.1`. Pull-request runs share a concurrency group per PR ref, so a new push cancels the superseded run; every other run has its own group and is never cancelled. Workflows use `contents: read`, actions pinned by SHA and `persist-credentials: false`.

`.github/workflows/release.yml` runs on a `v*` tag and on manual dispatch. The gates always run; the publish job runs only when the ref is a `v*` tag, so a manual run on a branch checks the gates and skips publishing, while a manual run on a `v*` tag publishes like the tag push. It is described in the next section.

```mermaid
flowchart LR
  pr(["PR or push to main"]) --> btp
  pr --> aot
  pr --> dbg
  manual(["Manual dispatch"]) --> btp
  manual --> aot
  manual --> dbg
  manual --> ld
  manual --> fz
  weekly(["Weekly schedule"]) --> ld
  weekly --> fz
  weekly --> ph
  subgraph ci["ci.yml"]
    btp["build-test-pack: Release build and test, script tests, seed replay, pack, G6 --allow-known"]
    dbg["debug-test: Debug build, full suite, allocation counts unasserted"]
    aot["aot-smoke: publish linux-x64 and run"]
    ld["tokeniser-differential: 10^6 inputs"]
    fz["fuzz: unescaper 600 s, request 1800 s"]
    ph["differential: placeholder until P3"]
  end
  tag(["v* tag or manual"]) --> gates
  subgraph rel["release.yml"]
    gates["gates, no secret: pack.sh, script tests, seed replay, AOT smoke, publish.sh --gates-only, upload packages"]
    pub["publish, environment production: verify gate record, NuGet login (OIDC), publish.sh --push"]
  end
  gates -->|"v* tag only"| pub
  pub --> nuget[("nuget.org")]
```

## Releasing

`release.yml` runs on a `v*` tag. Its `gates` job builds, tests, packs and runs every gate without any secret: `scripts/pack.sh` (restore, build, test, pack), the script tests, the fuzz seed replay, the Native AOT smoke, and `publish.sh --gates-only` (the licence gate, the README gate, which fails while the package README still holds the consumer-contract placeholder, and the G6 gate with the known-violations waiver). A separate `publish` job then verifies the recorded package hashes and pushes the package files. It authenticates with nuget.org Trusted Publishing: the job exchanges its GitHub OIDC token (`id-token: write`, granted to that job only) for an API key that lasts about an hour, so no long-lived key is stored anywhere. The publish job never restores, builds or runs package code. The gate record's hash travels as a job output, and `publish` checks the downloaded files against it.

The tag must equal the package version, `<Version>` in `Directory.Build.props`, which is currently `0.1.0`: the tag for this release is `v0.1.0`. The `gates` job rejects a tag that is not SemVer, and `publish.sh --confirm` rejects a tag that differs from the `.nupkg` version.

**Before the first release, set up both sides:**

1. Create the `production` environment (repository Settings, Environments). The publish job names it, and GitHub creates a missing environment on first use without any protection. Configure it with:
   - a deployment rule that allows only tags matching `v*` (Deployment branches and tags, Selected branches and tags, ref type Tag);
   - the `NUGET_USER` secret, stored in this environment only: your nuget.org username (profile name, not an email address). It is an identifier, not a credential;
   - optionally, required reviewers, so every push to nuget.org waits for approval. This repository's `production` environment has none, because it has a single maintainer (spec §16.4).

   The OIDC token does not pin a ref, so the `v*` deployment rule is what stops a branch run from obtaining a key, and the tag ruleset limits who can create the tag. Add a tag ruleset (Settings, Rules) that restricts who can create `v*` tags, with the release roles on its bypass list; the repository uses one named `release-tags`. Without required reviewers, these two settings are the only gates on who can publish.
2. Create a Trusted Publishing policy on nuget.org (username menu, Trusted Publishing) with repository owner `EccentricBlock`, repository `EccentricWare.Web3.RPC`, workflow file `release.yml` (file name only, no path) and environment `production`. Scope it to the package glob `EccentricWare.Web3.RPC`, and allow publishing new packages for the first release: a policy applies to every package its owner holds, so the glob keeps it narrow.

While `EccentricWare.Web3.DataTypes` brings in EF Core (see the G6 note under Scripts), the release gate runs with the maintainer's waiver for the 10 known packages; a new or changed forbidden dependency stops the `gates` job before any publish.

A version nuget.org already holds is never skipped: the push fails with 409 Conflict. If the `.nupkg` push succeeds but the `.snupkg` push fails, re-running the release therefore fails too. Recover by downloading the run's `packages` artifact and pushing the symbols by hand, with a push-scoped API key you create on nuget.org for the occasion (the workflow's own key is not exposed):

```bash
dotnet nuget push EccentricWare.Web3.RPC.<version>.snupkg --api-key <key> --source https://api.nuget.org/v3/index.json
```
