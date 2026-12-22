# Agent start here

Entry document for an LLM coding agent that has no prior context on this repository. Read it first, then follow the read order below. Facts here were checked against the repository at version 0.1.0. Recount anything you quote, such as test totals.

## What this is

`EccentricWare.Web3.RPC` is a .NET 10 library: an allocation-free, fail-closed JSON-RPC 2.0 request codec for EVM nodes, meant to sit in front of a node as a firewall or proxy. The version is 0.1.0 (`Directory.Build.props`). Today it contains the request side only: ingest (span, sequence, borrowed memory, stream), a non-throwing tokeniser, the request walk with limits, profiles (`Strict`, `Compatible`, `Permissive`) and node dialects, pooled envelopes and buffers, error and batch writers, and an event hub with sinks and rate limiting. It does not yet contain method registry content (`RpcMethodRegistryBuilder.Build()` returns an empty registry, so every method is `Unlisted`), EVM extraction, a response parser, forward builder, interception pipeline or transports. Under `src/EccentricWare.Web3.RPC`, the `Evm/`, `Proxy/`, `Pipeline/`, `Correlation/` and `Transport/` folders hold enums and limits only.

Release status:

- 0.1.0 is published on nuget.org (tag `v0.1.0` on `main`, released through `release.yml` on 2026-12-22). The next version needs the bump and API baseline steps in [AGENTS.md](AGENTS.md) (releases and public API).
- The strict G6 dependency gate is waived (maintainer decision, 2026-12-22). `EccentricWare.Web3.DataTypes` 2.1.0 pulls in EF Core and `Microsoft.Extensions.*`; CI and the release gate both tolerate exactly the 10 packages in `scripts/g6-known-violations.txt` and fail on anything else (risk R5, spec §4.4). See [docs/maintenance.md](docs/maintenance.md).
- `PublicAPI.Shipped.txt` holds the published 0.1.0 API; `PublicAPI.Unshipped.txt` holds only `#nullable enable` until new API is added. New API goes in `PublicAPI.Unshipped.txt` (spec §16.5).
- The first work landed on `main` through pull request #2; the release preparation through pull request #3.
- Some XML docs (for example `Parsing/RpcParserLimits.cs`) say "Not enforced in 0.1.0": that is the current version. The phase roadmap in the guides and in [docs/implementation-context.md](docs/implementation-context.md) lists future phases under versions 0.2.0 to 0.7.0 (spec §16.5).

## Read order

1. [AGENTS.md](AGENTS.md): the binding rules. Everything below distils it; it wins on any conflict.
2. [docs/implementation-context.md](docs/implementation-context.md): live status, pending work packages, decisions in force, risks, environment notes.
3. [docs/README.md](docs/README.md): index of all documentation.
4. [docs/maintenance.md](docs/maintenance.md) and [docs/maintenance/development.md](docs/maintenance/development.md): build, test, scripts, CI, release, toolchain, test conventions, how to change behaviour safely.
5. [docs/guide/README.md](docs/guide/README.md): reading order for the guides. For the code, read [architecture](docs/guide/architecture.md), [memory and lifetime](docs/guide/memory-and-lifetime.md) and [parsing](docs/guide/parsing.md) first, then the guide for the area you change.
6. [docs/design-spec.md](docs/design-spec.md): the governing specification, about 360 KB and 3,400 lines. Do not read it whole.

### Navigating the specification

- Sections are cited with the section sign and a number (`§6.1`). Code comments and guides cite sections, so open the spec at the section you meet.
- Start with §0 (conventions). Appendix F (normative enumerations) wins over body text. A rule that lives only in a code comment, guide or README is not normative until the spec carries it. Text marked **Pending** is decided but not implemented; "Today" text describes the code.
- Never renumber sections, and never cite line numbers or documents outside the repository.

| Topic | Section |
| --- | --- |
| Goals, non-goals, scope | §1 |
| Findings that shaped the design | §3.2 |
| Architecture, folder layout | §4 (folders §4.2, EF Core removal §4.4) |
| Memory and ownership: pools, budget, lifetimes, writers | §5 (pools §5.3 to §5.9, segmented payloads §5.10, firewall profile §5.11) |
| Request parsing: walk, limits, invariants, profiles, dialects, precedence | §6 |
| Envelope API, error mapping | §7 (mapping §7.4) |
| Methods and classification | §8 |
| EVM requests | §9 |
| Responses | §10 |
| Writers and proxy composition | §11 |
| Interception pipeline | §12 |
| Events and diagnostics | §13 |
| Transports | §14 |
| Security model, consumer contract | §15 (rules §15.3) |
| Build, packaging, release, versioning | §16 (versioning §16.5) |
| Testing and fuzzing | §17 |
| Performance targets | §18 |
| Risk register | §19 |
| Implementation phases | §21 |
| Method table, key tables, references, normative enums | Appendices A, B, C and F |

## Repository map

| Folder or file | Contents |
| --- | --- |
| `src/EccentricWare.Web3.RPC` | The library, the only packed project. |
| `test/EccentricWare.Web3.RPC.Tests` | MSTest suite (folders by area, shared helpers in `TestSupport/`). |
| `test/EccentricWare.Web3.RPC.FuzzTests` | SharpFuzz harnesses `unescaper` and `request`. |
| `test/EccentricWare.Web3.RPC.AotSmoke` | Native AOT smoke app; exits 1 on any failure. |
| `test/EccentricWare.Web3.RPC.ConsumerSmoke` | Consumes the packed `.nupkg` like an outside consumer for the G6 check. Not in the `.slnx`. |
| `test/corpus/fuzz` | Committed fuzz seed corpora and dictionary. Byte-exact (`.gitattributes`). |
| `bench/EccentricWare.Web3.RPC.Benchmarks` | BenchmarkDotNet suites (tokeniser, parser, events, pools, baselines). |
| `scripts/` | `pack.sh`, `publish.sh`, `check-dependencies.sh`, `fuzz.sh`, `replay-fuzz-seeds.sh`, `g6-known-violations.txt`, `tests/` (script tests and fixtures), `fixtures/` (Go key-matching generator). |
| `docs/` | Specification, guides, maintenance, benchmarks, `tools/ApiIndex`. |
| `.github/workflows` | `ci.yml` and `release.yml`. |
| Root files | `Directory.Build.props`, `Directory.Packages.props`, `global.json`, `EccentricWare.Web3.RPC.slnx`, `AGENTS.md`, `README.md`. |

Library folders (`src/EccentricWare.Web3.RPC`, layout per spec §4.2):

| Folder | Contents |
| --- | --- |
| `Core/` | Envelope, message model, statuses, flags, `RpcOptions`, `RpcFlagSets`. Root namespace. |
| `Parsing/` | `RpcParser`, profiles, dialects, limits, tokeniser, request walk, key matching, unescaping. |
| `Ingest/` | `RpcPayloadReader`, `StreamReadOperation`, ingest options and time limits. |
| `Buffers/` | `RpcBufferPool`, small and large pools, `BoundedObjectPool`, `EnvelopeState`, arena, writer. |
| `Writing/` | `RpcErrorWriter`, `RpcBatchWriter`, `RpcErrorMapping`, error codes. |
| `Diagnostics/` | `RpcEventHub`, sinks, event catalogue, rate limiter. |
| `Fields/` | Field and fact types; filled from P3. |
| `Methods/` | Registry types and builder; empty until P2. |
| `Evm/`, `Proxy/`, `Pipeline/`, `Correlation/`, `Transport/`, `Solana/` | Status enums, limits and reserved ids only. |

## Commands

Run from the repository root. SDK: .NET 10.0.1xx only. `global.json` asks for 10.0.100 with `rollForward: latestFeature`, so a 10.0.2xx SDK would be picked up if installed; CI fails unless `dotnet --version` starts with `10.0.1`, because the analyzer set is verified on that band. Script tools: bash, `jq`, `zip`, `unzip`, `sha256sum`.

| Task | Command |
| --- | --- |
| Build | `dotnet build EccentricWare.Web3.RPC.slnx -c Release` |
| Test (pass or fail) | `dotnet test EccentricWare.Web3.RPC.slnx -c Release` |
| Test in Debug (CI also runs it) | `EW_RPC_ALLOCATION_ASSERTS=off dotnet test EccentricWare.Web3.RPC.slnx -c Debug` |
| Script tests | `scripts/tests/run.sh` |
| Fuzz seed replay (build Release first) | `scripts/replay-fuzz-seeds.sh` |
| Native AOT smoke | `dotnet publish test/EccentricWare.Web3.RPC.AotSmoke -c Release -r linux-x64 -o artifacts/aot-smoke` then `artifacts/aot-smoke/EccentricWare.Web3.RPC.AotSmoke` |
| Pack (restore, build, test, pack) | `scripts/pack.sh` |
| G6 check as CI runs it | `scripts/check-dependencies.sh --allow-known` (needs a packed package) |
| Fuzz one target | `scripts/fuzz.sh <unescaper\|request> --seconds 600` (Linux, clang with libFuzzer) |
| Benchmarks (quiet machine only) | `dotnet run -c Release --project bench/EccentricWare.Web3.RPC.Benchmarks -- --filter '*RequestParse*'` |
| Regenerate the public API index | `dotnet run --project docs/tools/ApiIndex -c Release` (`--check` writes nothing and exits 1 if stale) |

- Release judges pass or fail. Debug runs `Debug.Assert` invariants; run it as well when you touch the walk. Allocation guarantees hold in Release only (spec §5.7).
- Run the API index tool after any change under `src/EccentricWare.Web3.RPC/`. Details: [docs/tools/README.md](docs/tools/README.md).
- Set `MSBUILDDISABLENODEREUSE=1` for builds that run beside other work, and check the build error count before trusting a test count (`--no-build` has run a stale DLL).
- Benchmarks: close other heavy work and record the machine load first. Make no contended performance claim from a virtual machine.
- More on which checks fit which change: "Changing behaviour safely" in [docs/maintenance/development.md](docs/maintenance/development.md).

## Working rules

Distilled from [AGENTS.md](AGENTS.md), [docs/maintenance/development.md](docs/maintenance/development.md) and [docs/implementation-context.md](docs/implementation-context.md). Read AGENTS.md for the full text.

- Discovery: use the `codebase-memory-mcp` graph tools first, filesystem search second. Verify consequential findings against current source.
- Tests: every code change adds automated coverage for normal behaviour, edge cases, invalid data, failure paths and adversarial inputs. A fix adds a regression test.
- Review: delegate non-trivial work to a separate read-only adversarial review agent; correct material findings. At most 3 sub-agents at once.
- Style: British English, no emojis, descriptive names (no numbered `Task` or `Phase` names). No AI attribution, signatures or generated-by text in code, documents, commits or pull requests.
- Git: add new commits only, one per work package after its review. Never rewrite history or force-push. Keep one draft pull request for the branch. Do not merge, tag or publish unless the owner says so.
- Authority: the spec governs. Record spec changes in the specification and keep `§` citations accurate. Do not weaken a requirement, invariant or safeguard without explicit authorisation.
- Build: warnings are errors; every public member needs an XML comment (CS1591 is an error).
- Public API: add new members to `src/EccentricWare.Web3.RPC/PublicAPI.Unshipped.txt`; the analyzer fails the build otherwise.
- Comments: short, rationale only. Mark a deliberate shortcut as `shortcut: <the limit>, <when to upgrade>` and report consequential ones at completion.
- Dependencies: do not modify the sibling `EccentricWare.Web3.DataTypes` repository from here. Justify any new dependency.
- Honest reporting: never claim completion or a passing check you did not run. State failures, skipped checks and limits.
- Clean up temporary resources you create (builds, worktrees, caches). Never remove shared or pre-existing ones.

## Pending work

In this order, as [docs/implementation-context.md](docs/implementation-context.md) states it (spec §21):

| Order | Work package |
| --- | --- |
| 1 | `ingest-cancellation-dispatch` |
| 2 | `spec-alignment-fixes`, with README, flag-set, dialect and range-check items |
| 3 | `contention-counters` |
| 4 | `segmented-payloads` (first package `segmented-baseline`) |
| 5 | Performance review (spec §18) |

The detailed plan for these packages is not part of this repository; ask the maintainer before starting any of them.

Phases P2 to P8 (registry, EVM extraction, EIP-712, responses and pipeline, HTTP, WebSocket, full differential matrix) are not started; see the phase plan in the same file.

The spec outlines the work in §5.10 and §21. A local `archive/` folder (with `archive/MOVES.md`) may hold retired planning material; it is git-ignored, does not exist on a clone, and nothing here depends on it.

No known release blockers in the repository: the G6 waiver and the filled `PublicAPI.Shipped.txt` are described above. Open risks (`default(RpcMessage)` reads as `Success`, seqlock fence needs an ARM64 run, the `eth_call` parse ratio of 3.09 times against a provisional 2.5 times) are listed in the implementation context.

## Release process

- A release is a `v<Version>` tag; the tag must equal `<Version>` in `Directory.Build.props` (`v0.1.0`, the version published today).
- `.github/workflows/release.yml` runs the `gates` job with no secret: `scripts/pack.sh`, script tests, seed replay, AOT smoke, then `publish.sh --gates-only` (licence, README and G6 gates; G6 tolerates the known list).
- The `publish` job runs only for a `v*` tag after the gates pass. It verifies the recorded package hashes, logs in with `NuGet/login` (nuget.org Trusted Publishing, OIDC, no stored API key) and runs `publish.sh --push`.
- That job uses environment `production`, which needs a deployment rule allowing only `v*` tags and the `NUGET_USER` secret. A tag ruleset named `release-tags` restricts who can create `v*` tags.
- Setup, recovery from a half-failed push and the nuget.org policy fields are in [docs/maintenance.md](docs/maintenance.md).
- Agents must not tag or publish.

## Pitfalls

- `docs/` is tracked and public. Never put secrets, private hostnames, absolute home paths or private repository names there, or in this file.
- `archive/` is git-ignored and local-only. Do not link to it from tracked files.
- Envelopes hold pooled buffers. Dispose every `RpcEnvelope` on every path; disposing a default envelope is safe. Do not dispose one from a finaliser.
- `src/EccentricWare.Web3.RPC/README.md` is the page nuget.org shows and carries the consumer contract. `publish.sh` gates on it: it must exist and must not contain the `CONSUMER-CONTRACT-PLACEHOLDER` marker.
- The files under `scripts/tests/fixtures` (`.nuspec`, `deps.json`, `g6-known-violations.txt` copy) are test data for the script tests. Do not edit them to "fix" a real package; the tests use their own allow-list copy.
- The nuget.org Trusted Publishing policy does not pin a ref. The `production` environment's `v*` rule and the tag ruleset are the only gates on who can publish.
- `Directory.Build.props` removes `Microsoft.EntityFrameworkCore.dll` from this repository's outputs, but packed consumers still receive EF Core. ConsumerSmoke opts out (`ExcludeEntityFrameworkCore=false`) so G6 sees the real picture.
- Keep `Microsoft.CodeAnalysis.PublicApiAnalyzers` at 5.0.0: 5.3 and later need a newer compiler than SDK 10.0.1xx ships.
- Allocation tests measure inside GC-free windows and carry `[DoNotParallelize]`. Read the "Allocation tests" section of [docs/maintenance/development.md](docs/maintenance/development.md) before you trust or change a zero-allocation result.
- Tests that assert allocation counts use the `AllocationGuarantee` category and `Allocations.Check(...)`; the 10^6 tokeniser differential is Skipped unless `EW_RPC_LONG_DIFFERENTIAL=1`.
- Some editing tools turn a single-backslash `\uXXXX` in test sources into the literal character. Write `"\\u..."` and check byte by byte.
- Create git worktrees by hand at an explicit commit, outside the repository. Do not rely on automatic worktree isolation: it can base the worktree on the wrong commit.
- Fuzz crash inputs you fix belong in `test/corpus/fuzz/<target>/`; the seed folders are replayed in CI and the replay count must match the folder.
