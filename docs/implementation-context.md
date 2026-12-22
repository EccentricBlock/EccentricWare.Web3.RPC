# Implementation context

Current status, plan and decisions for the EccentricWare.Web3.RPC build, for maintainers and LLM agents who pick the work up. After a break or a context compaction, read this file, then `AGENTS.md`, then the sections of [design-spec.md](design-spec.md) that the next piece of work names. Figures were checked against the repository at version 0.1.0. Recount anything you rely on, such as test totals, before you quote it.

## Status

| Field | Value |
| --- | --- |
| Version | 0.1.0 (`Directory.Build.props`), the first publish, released on 2026-12-22 (tag `v0.1.0`). The package ships the request-side codec only (spec §16.5). |
| Delivered | P0 (scaffolding), P1 (request parsing, buffers and pools, error writers, event hub), the P1 remediation packages, the proxy API additions, test rigour work and the contention-free pools (commits `98b22a3` to `2d9fb2a`) and the Trusted Publishing release workflow (`9bd695c`). |
| Branch | `main`. The work arrived through pull request #2 (a single commit on the initial commit `08b630c`). |
| Specification | `design-spec.md`, Draft 0.8. Text marked **Pending** is normative but not implemented; spec §0 explains how to read it. |
| Pending code work | In this order (spec §21): `ingest-cancellation-dispatch`, `spec-alignment-fixes` (with the README, flag-set, dialect and range-check items), `contention-counters`, then `segmented-payloads` (its first package is `segmented-baseline`). Then the performance review (spec §18). The detailed plan for these packages is not part of this repository; ask the maintainer before starting any of them. |
| Known waivers | Strict G6 would fail while `EccentricWare.Web3.DataTypes` 2.1.0 pulls in EF Core. The maintainer waived it on 2026-12-22: CI and the release gate tolerate the 10 packages in `scripts/g6-known-violations.txt` (risk R5, spec §4.4) and fail on any other forbidden dependency. Switch both to `--strict` when DataTypes ships without EF Core. `PublicAPI.Shipped.txt` holds the 0.1.0 API baseline (spec §16.5). |
| Tests | 2,246 in Release at version 0.1.0 (2,245 passed, 1 skipped), measured on 2026-12-21 with `dotnet test EccentricWare.Web3.RPC.slnx -c Release`. The skipped test (the 10^6 tokeniser differential) is Skipped unless `EW_RPC_LONG_DIFFERENTIAL=1`. Script tests: `scripts/tests/run.sh`. |

## Authority and conventions

- The specification governs. Appendix F (normative enumerations) wins over body text (spec §0). Code and comments cite `§` sections; never renumber them, and never cite line numbers or documents outside the repository.
- `AGENTS.md` rules apply to all work: tests for every code change, independent adversarial review of non-trivial work by a separate read-only agent, `shortcut: <the limit>, <when to upgrade>` tags for deliberate shortcuts, British English, no AI attribution in code, commits or pull requests.
- Public API changes go in `src/EccentricWare.Web3.RPC/PublicAPI.Unshipped.txt` with an XML comment on each member; the analyzer fails the build otherwise.
- Git: commit per work package after its review; never rewrite pushed history or force-push; push each new commit to the branch; keep one draft pull request against `main`. Do not merge, tag or publish without the owner's instruction.
- Sibling repository `EccentricWare.Web3.DataTypes` is a dependency: do not modify it from here. It is a public repository; read its own documentation for its API.

### Decisions in force

The decisions that shape day-to-day work:

| Decision | Summary |
| --- | --- |
| Stream faults | Body-stream faults: `RpcParseStatus.PayloadAborted = 7`; a deadline gives `PayloadTimeout`; only caller-token cancellation throws. |
| Batch framing | `DuplicateId` and `MixedBatch` reuse the Strict `InvalidItem` framing. |
| Envelope-state pool | Envelope-state pool capacity is an option; the allocation gate is 0 B/op while live envelopes do not exceed capacity. |
| Tokeniser | A custom non-throwing tokeniser everywhere (option B of risk R1). Open for P5: §10.5 streaming validation needs an incremental tokeniser or a justified incremental `Utf8JsonReader`. |
| Fail-closed API | Fail-closed API: failed messages expose no method or params; `IsPayloadSuccess` and `AllMessagesSucceeded` replace `IsSuccess`. |
| Forwarding rule | Forwarding rule before P5: forward the raw bytes only when `AllMessagesSucceeded` and no `RawForwardingUnsafe` flag; otherwise re-frame from `Range` slices. The package README holds the consumer contract. |
| Event sink and samples | `RpcChannelEventSink` and `RpcEventRecord` arrive in P6; `/samples/` in P8. |
| Pre-release | Ended with the first publish (0.1.0, 2026-12-22). SemVer applies from now on, so a break to a published member needs a migration note. |
| §16.5 note | The first publish is 0.1.0, tag `v0.1.0`. |

## Phase plan

Phases come from spec §21.

| Phase | Version | Deliverable (summary) | Status |
| --- | --- | --- | --- |
| P0 | 0.0.1 | Scaffolding (§16) | Done |
| P1 | 0.1.0 | Buffers, arena, handles, pools, ingest, tokeniser, envelope walk, limits, invariants, profiles, dialects, writers, event hub | Done; this is the first published version |
| Remediation and segmentation | after 0.1.0 (version chosen at release preparation) | P1 remediation, proxy API additions, test rigour, contention-free pools: done. Then the four pending packages above | Partly done (see Status) |
| P2 | 0.2.0 | Registry, classification, `GetDescriptor` | Not started |
| P3 | 0.3.0 | EVM extraction, grammar, facts, raw transactions, differential harness | Not started |
| P4 | 0.4.0 | EIP-712 | Not started |
| P5 | 0.5.0 | Responses, request writer, forward builder, merger, canonicaliser, interceptors | Not started |
| P6 | 0.6.0 | HTTP transport, middleware, telemetry, `RpcChannelEventSink` | Not started |
| P7 | 0.7.0 | WebSocket | Not started |
| P8 | 1.0.0-rc | Full differential matrix, fuzzing campaign, gates frozen, README, `/samples/` | Not started |

0.1.0 is published, so the remediation packages and segmentation ship in the next release, whose version is chosen when it is prepared; later phases are minor releases towards 1.0 (spec §16.5). The Pending items in the spec's "Breaking changes after 0.1.0" list (§16.5) are breaks against the published package and need migration notes.

## Where things are in the specification

| Topic | Section |
| --- | --- |
| Goals, non-goals, scope | §1 |
| Findings that shaped the design (D1 to D11) | §3.2 |
| Architecture, folder layout | §4 (folders §4.2) |
| Memory and ownership: pools, budget, lifetimes, writers, segmented payloads (Pending) | §5 (pool design §5.3 to §5.9, segmented payloads §5.10, firewall profile §5.11) |
| Request parsing: walk, limits, invariants, profiles, dialects, status precedence | §6 |
| Envelope API | §7 (error mapping §7.4) |
| Methods and classification | §8 |
| EVM requests | §9 |
| Responses | §10 |
| Writers and proxy composition | §11 |
| Interception pipeline | §12 |
| Events and diagnostics | §13 |
| Transports | §14 |
| Security model and the consumer contract | §15 (rules §15.3) |
| Build, packaging, release, versioning | §16 |
| Testing and fuzzing | §17 |
| Performance targets | §18 |
| Risk register | §19 |
| Implementation phases | §21 |
| Method table, known-key tables, references, normative enums | Appendices A, B, C and F |

## Environment and tool notes

- .NET SDK 10.0.1xx. `global.json` asks for 10.0.100 with `rollForward: latestFeature`; CI installs the band itself.
- `EccentricWare.Web3.DataTypes` is ranged `[2.1.0,3.0.0)` in `Directory.Packages.props`. The EF Core exclusion lives in `Directory.Build.props`; the consumer smoke app opts out so the G6 check sees what a real consumer receives. DataTypes 2.1.0 sets `IsAotCompatible=False`.
- `Microsoft.CodeAnalysis.PublicApiAnalyzers` is pinned to 5.0.0; 5.3 and later need a newer compiler than SDK 10.0.1xx ships.
- Fuzzing: SharpFuzz 2.3.0; `scripts/fuzz.sh` builds the libfuzzer-dotnet driver from a pinned commit. Seed corpora live in `test/corpus/fuzz/`.
- Set `MSBUILDDISABLENODEREUSE=1` for builds and tests that run alongside other work, and redirect output to a file. After a rebase, check the build's error count before trusting a test count: `--no-build` has run a stale DLL.
- Create worktrees by hand with `git worktree add -b <branch> <path outside the repository> <commit>` at an explicit commit, and remove them when the package lands. Do not rely on an agent tool's automatic worktree isolation: it can base the worktree on the wrong commit.
- Some editing tools turn a single-backslash `\uXXXX` in test sources into the literal character. Write `"\\u..."` and check byte by byte.
- Benchmarks need a quiet machine: record the 1-minute load at each launch, and make no contended (multi-thread) performance claim from a virtual machine on a hybrid CPU. The pass rules are spec §17.6 and §18.

## Risks carried forward

- `default(RpcMessage)` reads as `Success` with no flags, so the envelope must never surface a zeroed message.
- P2's registry must reject Solana kinds 200 to 239 in EVM schemas (`RpcParamKind`, spec Appendix F).
- P3's fact accessors must check kind and status before reading the overlapped payload.
- The seqlock's full fence cannot be shown necessary on x86-64; it needs an ARM64 run.
- Two live tokenisers must never share deep-depth scratch.
- Allocation tests measure inside GC-free windows; read [maintenance/development.md](maintenance/development.md#allocation-tests) before you trust or change a zero-allocation result.
- The §18 `eth_call` parse ratio was 3.09 times the bare reader walk against a provisional 2.5 times when measured at P1 ([benchmarks/p1-results.md](benchmarks/p1-results.md)); the performance review after segmentation owns it.
