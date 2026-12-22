# Development

Toolchain, testing, fuzzing, benchmarks, contribution rules and how to change behaviour safely. Commands run from the repository root. Scripts, CI and releasing are in [../maintenance.md](../maintenance.md).

Checked against the source at version 0.1.0.

## Toolchain

| Item | Detail |
| --- | --- |
| SDK | .NET 10.0.1xx. `global.json` asks for `10.0.100` with `rollForward: latestFeature`, so a machine with 10.0.2xx would use that. Keep a 1xx SDK. |
| CI pin | Every job that runs `dotnet` installs `10.0.1xx` with `actions/setup-dotnet` into an empty `DOTNET_INSTALL_DIR`, then a "Check SDK band" step fails unless `dotnet --version` starts with `10.0.1`. |
| Script tools | bash, `jq`, `zip`, `unzip`, `sha256sum`. |
| Fuzzing | Linux, git and clang with libFuzzer (`CC`, default `clang`; CI uses `clang-18` plus `libclang-rt-18-dev`). |
| Docker | Runs the linters (CI does not run them). |

Lint commands (actionlint runs as your uid, so it can read workflow files that are not world-readable):

```bash
docker run --rm -v "$PWD":/repo:ro -w /repo koalaman/shellcheck:v0.11.0 scripts/*.sh scripts/tests/run.sh
docker run --rm --user "$(id -u):$(id -g)" -v "$PWD":/repo:ro -w /repo rhysd/actionlint:1.7.12 -no-color .github/workflows/ci.yml .github/workflows/release.yml
```

Build settings (`Directory.Build.props`, `Directory.Packages.props`, the library `.csproj`):

- `TreatWarningsAsErrors`, `AnalysisLevel=latest-recommended`, `EnforceCodeStyleInBuild`, nullable on.
- Library: `GenerateDocumentationFile` with CS1591 as an error, so every public member needs an XML comment.
- `Microsoft.CodeAnalysis.PublicApiAnalyzers` pinned at 5.0.0: it matches the Roslyn 5.0 compiler in SDK 10.0.1xx, and 5.3+ needs a newer compiler.
- `IsAotCompatible` on the library; the AOT smoke app turns ILC trim and AOT warnings into errors.
- `Deterministic`, plus `ContinuousIntegrationBuild` when `CI=true` (`pack.sh` always sets it), so PDB source paths map to `/_/`.
- Central package versions. `EccentricWare.Web3.DataTypes` is ranged `[2.1.0,3.0.0)`.
- Interim EF Core exclusion (spec §4.4, risk R5): every project drops `Microsoft.EntityFrameworkCore.dll`, but EF Core's own dependency graph still flows, and packed consumers still receive EF Core. ConsumerSmoke opts out (`ExcludeEntityFrameworkCore=false`) so the G6 check sees what a real consumer receives.
- The library grants `InternalsVisibleTo` to the Tests, FuzzTests and Benchmarks assemblies.

## Repository layout

| Project | Purpose | Run |
| --- | --- | --- |
| `src/EccentricWare.Web3.RPC` | The library; the only packable project. | `dotnet build EccentricWare.Web3.RPC.slnx -c Release` |
| `test/EccentricWare.Web3.RPC.Tests` | MSTest suite. | `dotnet test EccentricWare.Web3.RPC.slnx -c Release` |
| `test/EccentricWare.Web3.RPC.AotSmoke` | Native AOT app: parses, writes rejections, disposes. Exits 1 on any failure. | `dotnet publish test/EccentricWare.Web3.RPC.AotSmoke -c Release -r linux-x64 -o artifacts/aot-smoke && artifacts/aot-smoke/EccentricWare.Web3.RPC.AotSmoke` |
| `test/EccentricWare.Web3.RPC.ConsumerSmoke` | Restores the packed `.nupkg` from `artifacts/packages` like an outside consumer. Not in the `.slnx`. | `scripts/pack.sh && scripts/check-dependencies.sh` |
| `test/EccentricWare.Web3.RPC.FuzzTests` | SharpFuzz harnesses `unescaper` and `request`. Run alone, it replays files. | `scripts/replay-fuzz-seeds.sh` or `scripts/fuzz.sh` |
| `bench/EccentricWare.Web3.RPC.Benchmarks` | BenchmarkDotNet suites. Reaches internal types (tokeniser, pools) through `InternalsVisibleTo`. | `dotnet run -c Release --project bench/EccentricWare.Web3.RPC.Benchmarks -- --filter '*'` |
| `test/corpus/fuzz` | Seed corpora and `request.dict`. Byte-exact (`.gitattributes` sets `-text`). | Used by the fuzz scripts |

## Testing

### Layout

| Folder | Covers |
| --- | --- |
| `Buffers` | Exact, striped, small and large pools, `RpcBufferPool`, `PooledBufferWriter`, `PooledList`, the poison switch |
| `CoreTypes` | Contract types, layouts, field ids, flag sets, Appendix F enum transcription |
| `Diagnostics` | Event hub, catalogue, rate limiting, formatting, trace ids |
| `Envelope` | Accessors, state, leases, lifetime, payload, arena, GC and concurrency |
| `Ingest` | Stream reads, time limits, windows and quarantine, payload memory, cancellation storms |
| `Options` | Limits, profiles, dialects, method registry, builder |
| `Parser` | Public `RpcParser`, batches, parse events, failed-message exposure, status rank, concurrent and parallel allocation rows |
| `Strings` | Unescaper, key matcher, Go case folding (`Fixtures/go-call-object-keys.tsv`), duplicate-key set |
| `Tokeniser` | Corpus, depth, error offsets, rebase, differential against `Utf8JsonReader` |
| `Walk` | Request walk: limits, profiles, dialects, duplicates, deep nesting, invariants, random inputs |
| `Writing` | Error and batch writers, rejection goldens, JSON-RPC spec examples, id tokens |
| `TestSupport` | Shared helpers, not tests (see Conventions) |
| Project root | `LibraryAssemblyTests` (identity, version, `InternalsVisibleTo`, trimming metadata), `DataTypesReferenceTests`, `TestHostConfigurationTests`, `TestAssemblySetup` |

### Conventions

- `MSTestSettings.cs` parallelises at method level.
- Allocation, GC, concurrency and process-wide switch tests carry `[DoNotParallelize]` on the class or method, so other tests' allocations stay out of the measurement.
- Every test that asserts an allocation count carries `[TestCategory(Allocations.Category)]` (`AllocationGuarantee`: 61 test methods, counted from the source) and wraps those assertions in `Allocations.Check(...)`. Other assertions (pool state, status, sums) stay unwrapped.
- Shared helpers live in `TestSupport/` (namespace `EccentricWare.Web3.RPC.Tests.TestSupport`, imported by a global using, with `TestPools` also imported statically): pools, counting and recording sinks and array pools, clocks, payload and profile helpers, mutators, `ScriptedStream`/`YieldLatch` and the allocation harness (`Allocations`, `AllocationLedger`, `ConcurrentReadRounds`, `ParallelSyncRounds`).
- The test and fuzz projects set `EccentricWare.Web3.RPC.PoisonReturnedBuffers=true` (spec §5.3): returned buffers fill with `0xDB`, so a read after return shows up as wrong data.
- `TokeniserDifferentialTests` runs a 10⁴-input sample by default. The 10⁶ run sits in category `LongDifferential` and reports inconclusive (shown as Skipped) unless `EW_RPC_LONG_DIFFERENTIAL=1`.

### Running subsets

```bash
dotnet test test/EccentricWare.Web3.RPC.Tests -c Release --filter "FullyQualifiedName~EccentricWare.Web3.RPC.Tests.Walk"
dotnet test test/EccentricWare.Web3.RPC.Tests -c Release --filter TestCategory=AllocationGuarantee
EW_RPC_ALLOCATION_ASSERTS=off dotnet test test/EccentricWare.Web3.RPC.Tests -c Debug
EW_RPC_LONG_DIFFERENTIAL=1 dotnet test test/EccentricWare.Web3.RPC.Tests -c Release --filter TestCategory=LongDifferential
```

The long differential takes about a minute. Without the variable it passes as Skipped, so CI greps the log for `Passed Mutations_Full1M_MatchReader`.

### Debug and Release

- CI runs the full suite twice: in Release (`build-test-pack`, and `pack.sh` locally), and in Debug (`debug-test`) with `EW_RPC_ALLOCATION_ASSERTS=off`, so `Debug.Assert` invariants run in every test. The variable is read only by a Debug build; Release always asserts allocation counts. §5.7 sets the zero-allocation guarantees for Release builds.
- The former Debug-only 168 B row was not a library allocation. The test host polled its parent process on a pool thread every ~100 ms. The test csproj sets `_MSTestEnableParentProcessQuery=false` to stop it.
  - Trade-off: a killed test runner leaves `testhost` running. Look for stray processes after an aborted local run.
  - The property is internal to the test platform. `TestHostConfigurationTests.ParentProcessQuery_IsOff` fails if a rename stops it taking effect.
- Expensive shared test data is built once in `TestAssemblySetup` before any test runs, keeping large-object churn out of the parallel phase.
- Use Release to judge pass or fail. Run Debug as well when you touch the walk, so you catch `Debug.Assert` breaks.

### Allocation tests

- Warm up first, then measure with `Allocations.OnThisThread(action)` (synchronous code on one thread), `ParallelSyncRounds` (synchronous code on several threads) or `ConcurrentReadRounds` (async reads).
- All three measure inside a `GcFreeWindow`: a no-GC region started with `disallowFullBlockingGC`, so at most an ephemeral collection runs and `ArrayPool<T>.Shared` is not trimmed. A window counts only if no collection ran; a collection on any thread makes `GetAllocatedBytesForCurrentThread` report the unused allocation quantum (up to ~8 KB). A disturbed window is measured again, and five disturbed windows fail the test.
- Each window yields two counts:
  - per-thread bytes inside the measured brackets, asserted in every held window: 0 B, or the bound the spec sets (for example, at most one state per envelope beyond pool capacity). There is no minimum of N;
  - a process-wide cross-check: precise process-wide bytes minus bracketed bytes must be 0. A window with unattributed bytes (work queued to other threads, or test-host noise such as result serialisation) is measured again, and the row fails when all five windows have them.
- `ConcurrentReadRounds` and `ParallelSyncRounds` run workers on dedicated `WorkLoop` threads. Every item a loop runs is a bracket, so completions cannot race the await, and per-thread caches are warm after warm-up. The exact-pool allocation gate interleaves all readers on one loop, which is deterministic. `ConcurrentReadRounds.Run` starts with a priming round that holds every worker's first read pending at once, and `ParallelSyncRounds.Prime` does the same on request, so the exact state pool reaches one warm state per worker before measuring. Callers pre-fill the byte pool with `TestPools.Prefill`.
- `RuntimeWarmUp.TimerQueueLocks` runs once before the first window. Each per-processor timer-queue `Lock` allocates its wait event (280 B on .NET 10) the first time a thread waits, and the library's per-read `ITimer.Change` takes those locks.
- Use `GcFreeWindow` directly (with `AssertHeld`) only for a measurement written as a single window.
- Known limits, each tagged `shortcut:` in the code (the pools are exact, spec §5, so rows at every concurrency assert every measured round):
  - an off-thread allocation in only some windows or rounds passes if one is clean, while the on-thread or bracketed count is asserted in every held one (`Allocations.OnThisThread`, `ConcurrentReadRounds.Run`, `ParallelSyncRounds.Run`);
  - `GcFreeWindow.AssertHeld` call sites have no process-wide cross-check.

## Fuzzing

`scripts/fuzz.sh <unescaper|request> [--seconds N] [--corpus DIR] [-- libFuzzer flags]` (Linux, default 60 s):

1. Builds the `libfuzzer-dotnet` driver from a pinned commit into `artifacts/fuzz/driver`.
2. Publishes FuzzTests to `artifacts/fuzz/bin` and instruments only the library DLL with the `sharpfuzz` 2.3.0 tool (`.config/dotnet-tools.json`).
3. Runs libFuzzer with `-timeout=10`, the dictionary if present and `DOTNET_GCHeapHardLimit` defaulting to 2 GiB.

| Item | Location |
| --- | --- |
| Seeds (read only) | `test/corpus/fuzz/unescaper` (21 files), `test/corpus/fuzz/request` (56 files), `test/corpus/fuzz/request.dict` |
| Working corpus | `artifacts/fuzz/corpus/<target>` |
| Findings | `artifacts/fuzz/findings/<target>/`; the script exits non-zero |
| Reproduce | `artifacts/fuzz/bin/EccentricWare.Web3.RPC.FuzzTests <target> artifacts/fuzz/findings/<target>/crash-...` |

- `scripts/replay-fuzz-seeds.sh` replays every seed through the uninstrumented Release harness in under a second. It fails on a property violation, an empty seed folder, or a replay count that differs from the folder.
- CI job `fuzz` runs weekly (Monday 03:00 UTC) and on manual dispatch: `unescaper` for 600 s and `request` for 1,800 s. It uploads findings as `fuzz-findings-<target>` (30 days).

## Benchmarks

| Class | Job |
| --- | --- |
| `RequestParseBenchmarks`, `MalformedInputBenchmarks` | `ParserBenchmarkConfig`: 1 launch, 6 warm-up, 20 × 250 ms, median and P95 |
| `TokeniserValidBenchmarks`, `TokeniserMalformedBenchmarks` | `TokeniserBenchmarkConfig`: 1 launch, 4 warm-up, 15 × 200 ms |
| `PoolBenchmarks`, `PoolPathParseBenchmarks` | `ParserBenchmarkConfig`, as above |
| `EventsBenchmarks`, `ParseBaselines`, `MalformedInputBaselines` | BenchmarkDotNet `DefaultJob` |

`PoolBenchmarks` times the pool hot paths (`StateCycle`, `SmallBufferCycle`, `LargeBufferCycle`, `ParseEthCall`) at 1 and 16 threads, with no gap and a 1,500 ns gap between operations. `PoolPathParseBenchmarks` runs the §18 payloads (`eth_blockNumber`, `eth_call`, a batch of 100, the 4 MiB raw transaction) through the span, borrowed and stream entry points against the reader walk.

```bash
dotnet run -c Release --project bench/EccentricWare.Web3.RPC.Benchmarks -- --list flat
dotnet run -c Release --project bench/EccentricWare.Web3.RPC.Benchmarks -- --filter '*RequestParse*'
```

Reports go to `artifacts/benchmarks` (`--artifacts` overrides). Close fuzzers and other heavy work first, and record the machine load.

§18 status from the P1-scope verification run of 2026-12-06 ([`docs/benchmarks/p1-results.md`](../benchmarks/p1-results.md), version 0.1.0, before the pool work):

| §18 target | Measured | Status |
| --- | --- | --- |
| `eth_call` 412 B: ≤ 2.5 × reader walk, ≤ 1.6 µs, 0 B | Span 693.7 ns (3.09 ×), 0 B | Ratio not met; ceiling and 0 B met. Provisional until P2/P3 |
| Batch of 100 `eth_getBalance`: ≤ 60 µs, 0 B | 28.7 µs span, 0 B | Met |
| 4 MiB `eth_sendRawTransaction`: ≤ 3 ms end to end | Span 0.395 ms, stream 0.634 ms | P1 part met; end to end provisional until P3 |
| Malformed rejection: ≤ 12 µs, 0 B | 72 to 690 ns, 0 B | Met (open question on a batch of 100 with a late error: 26.5 µs) |
| Event, disabled sinks: ≤ 2 ns | 1.37 ns | Met |
| Event to a no-op sink: ≤ 50 ns | Warning 40.9 ns, 0 B | Met |

The later pool baseline (state, small-buffer and large-buffer cycles, and the §18 parse rows, before and after the pool work) is in [`docs/benchmarks/baseline-pools/README.md`](../benchmarks/baseline-pools/README.md).

## Contribution rules

From `AGENTS.md` and the project decisions:

- Tests: every code change adds automated coverage for normal behaviour, data flows, edge and boundary cases, invariants, invalid data, failure paths and adversarial inputs. Fixes add a regression test.
- Shortcuts: `shortcut: <the limit>, <when to upgrade>`. Never use one to bypass a requirement.
- Citations in code: cite spec sections (`§10.3`) from [../design-spec.md](../design-spec.md). Never cite line numbers, and never cite documents that are not in the repository.
- Public API: the analyzer fails the build on an untracked change. Add new members to `PublicAPI.Unshipped.txt` and give each one an XML comment.
- Guarantees: do not weaken or remove a requirement, invariant or safeguard without explicit authorisation, and check that each still holds after the change.
- Authority: the specification governs. A rule stated only in a code comment, a guide or a README is not normative until the specification carries it (spec §0).
- Style: British English, descriptive names (no numbered `Task` or `Phase` names) and concise comments that give the rationale. No emojis unless asked.
- No AI attribution, signatures or generated-by statements in code, documents, commits or PRs.
- `docs/` is tracked and public. Keep secrets, private hostnames, absolute home-directory paths and references to private repositories out of it.

## Changing behaviour safely

| You change | Run |
| --- | --- |
| Anything | `dotnet build EccentricWare.Web3.RPC.slnx -c Release`, then `dotnet test EccentricWare.Web3.RPC.slnx -c Release` |
| Tokeniser | The `LongDifferential` run above |
| Unescaper or parser | `scripts/replay-fuzz-seeds.sh`, then `scripts/fuzz.sh <target> --seconds 600` on an idle machine. Add each fixed crash input to `test/corpus/fuzz/<target>/` |
| Walk or `Debug.Assert`s | The `Walk` filter in Debug as well as Release |
| Hot paths | The allocation filter several times, then the relevant benchmark class against the §18 table |
| Public API | `PublicAPI.Unshipped.txt`, then the AOT smoke |
| Packaging or dependencies | `scripts/pack.sh && scripts/check-dependencies.sh --allow-known` |
| Scripts or workflows | `scripts/tests/run.sh`, shellcheck and actionlint |

Refactors that claim no behaviour change use an equivalence check:

1. Build the base commit and the change side by side, for example in a git worktree.
2. Drive the same generated inputs through every entry point (span, borrowed, stream) and configuration (profiles, dialects, limits).
3. Serialise each observable result (status, per-message status, fields, rejection bytes) as one row, then diff the two outputs. Accept only 0 differences.
4. Inject mutants into the change to prove the harness catches them.

The structural refactor of 4e711c6 was checked with 10⁵ inputs × 8 configurations (1 M rows) and again with 1.1 M rows × 48 configurations. No harness is committed, so write one for the change. Compare allocation-test stability as well: run the base and the change several times each with `MSBUILDDISABLENODEREUSE=1`.
