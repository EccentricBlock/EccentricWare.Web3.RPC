# P1 benchmark results

Measured on 2026-12-06 on the P1 build (then versioned 0.1.0) against spec §18. Later pool work is measured in [baseline-pools/](baseline-pools/README.md). Raw BenchmarkDotNet reports land under `artifacts/benchmarks/results/` (git-ignored).

## Machine and conditions

| Item | Value |
| --- | --- |
| Machine | x64 development machine, 16 logical cores |
| OS | Linux |
| Runtime | .NET SDK 10.0.115, runtime 10.0.15, X64 RyuJIT x86-64-v3 |
| Fuzzing | No `libfuzzer-dotnet` process ran during either benchmark run (the last fuzz run ended at 10:24:56) |
| Load, run on the old base (`f87fc0b`, an earlier commit later reworded as `a702a6f`; it is no longer in the history) | 1.68 at the start; 1-minute load 1.17 to 3.86 during the run (10:26 to 10:56) |
| Load, run on the rebased build (`270a28d` plus this package) | 1.67 at the start; 1-minute load 1.00 to 1.67 during the run (10:58 to 11:15) |

The benchmark process itself keeps about one core busy, so a 1-minute load near 1 is the floor.

## Jobs

| Suite | Job |
| --- | --- |
| `RequestParse`, `MalformedInput` | `ParserBenchmarkConfig` ("P1"): 1 launch, 6 warm-up and 20 measured iterations of 250 ms, with median and P95 |
| `Tokeniser` | `TokeniserBenchmarkConfig` (the R1 job): 1 launch, 4 warm-up and 15 iterations of 200 ms |
| `Events`, `Baselines` | BenchmarkDotNet `DefaultJob` |

`RequestParse` and `MalformedInput` use the public `RpcParser` with a fresh `RpcBufferPool`, an empty registry and events disabled. Every measured call includes `Dispose`, which returns and clears the pooled buffers. P1 has no classification, extraction or hex decode, so the parse figures cover ingest, walk and clear.

## §18 verdicts

The figures come from the rebased build unless the row says otherwise.

| §18 row | Measured | Verdict |
| --- | --- | --- |
| `eth_call` (412 B), Strict: at most 2.5 × the bare `Utf8.IsValid` + `Utf8JsonReader` walk, at most 1.6 µs, 0 B | Walk 224.6 ns. Span entry 693.7 ns (3.09 ×), borrowed 664.1 ns (2.96 ×), stream 909.8 ns (4.05 ×). 0 B on every entry point | **Not met** on the ratio; met on the 1.6 µs ceiling and 0 B. Provisional, because P2 and P3 add classification and extraction to the same budget |
| Batch of 100 `eth_getBalance`: at most 60 µs, 0 B | Strict: span 28.7 µs, borrowed 28.8 µs, stream 29.7 µs; 0 B | **Met** |
| About 4 MiB `eth_sendRawTransaction`, end to end with grammar and hex decode: at most 3 ms (the P1 working target for the walk plus clear was about 0.6 ms or less) | Span (copy, walk, clear) 0.395 ms; borrowed 0.156 ms; stream with progressive growth 0.634 ms. 0 B (see the note on the stream row) | **Met** for the P1 part on span and borrowed; the stream path is 0.634 ms, just above 0.6 ms. The 3 ms end-to-end target stays **provisional** until the P3 grammar and decode exist |
| Malformed JSON rejection: at most 12 µs and 0 B | §17.6 cases on the 412 B `eth_call`: 72 ns (bad UTF-8) to 690 ns (trailing content) on the span entry point, 53 to 660 ns borrowed; 0 B | **Met** |
| Event with disabled sinks: at most 2 ns | `Emit` 1.37 ns; `IsEnabled` below timer resolution | **Met** |
| Event delivered to a no-op sink: at most 50 ns (headline: a delivered Warning event) | Warning 40.9 ns; Error 38.4 ns; suppressed Warning 24.7 ns; 0 B | **Met** |

Notes:
- **`eth_call` ratio.** The production tokeniser walks `eth_call` in 0.79 × the reader walk (Tokeniser suite), so the parser's remaining cost, about 450 ns, sits outside the tokeniser: state rent, the payload copy, envelope and duplicate-key bookkeeping, and clearing on dispose. The borrowed entry point skips the copy and still reaches 2.96 ×.
- **4 MiB stream "1 B".** BenchmarkDotNet reports 1 B per operation for the 4 MiB stream case only. `ParserAllocationTests.FourMiBRawTransaction_AllocatesNothingAfterWarmUp` measures the same path (with and without a declared length) with `GC.GetTotalAllocatedBytes(precise: true)` and finds 0 B, so the figure is attributed to activity on other threads during the 0.6 ms operations, not to the parser.
- **Batch of 100 with a syntax error in the last item.** Rejection takes 26.5 µs (span) and 24.7 µs (borrowed), above 12 µs. The walk must cross 99 valid items first; a valid batch of 100 takes 28.7 µs. This case is not in the §17.6 `MalformedInput` list, but the §18 row does not limit payload size, so the owner should confirm how the 12 µs target applies to large payloads.

## Rebased build: `RequestParse` (Strict; mean)

| Payload | Reader walk | Span | Borrowed | Stream | Span ratio | Allocated |
| --- | --- | --- | --- | --- | --- | --- |
| `eth_blockNumber` | 79.8 ns | 355.1 ns | 323.5 ns | 548.0 ns | 4.45 | 0 B |
| `eth_call` (412 B) | 224.6 ns | 693.7 ns | 664.1 ns | 909.8 ns | 3.09 | 0 B |
| Raw tx 1 KiB | 117.6 ns | 394.7 ns | 354.4 ns | 603.3 ns | 3.36 | 0 B |
| Raw tx 128 KiB | 3.83 µs | 8.43 µs | 4.06 µs | 10.40 µs | 2.20 | 0 B |
| Raw tx 4 MiB | 153.9 µs | 394.7 µs | 155.9 µs | 634.5 µs | 2.56 | 0 B (stream: 1 B, see notes) |
| Batch of 10 | 877.6 ns | 3.11 µs | 3.09 µs | 3.38 µs | 3.55 | 0 B |
| Batch of 100 | 8.48 µs | 28.74 µs | 28.84 µs | 29.68 µs | 3.39 | 0 B |

Compatible and Permissive are within 5% of Strict on every payload (for example `eth_call` span 694.2 ns and 698.7 ns; batch of 100 span 27.9 µs and 29.0 µs).

## Rebased build: `MalformedInput` (Strict; mean)

| Case | Span | Borrowed | Allocated |
| --- | --- | --- | --- |
| Truncated mid-string | 612.2 ns | 582.7 ns | 0 B |
| Truncated after a colon | 659.0 ns | 606.5 ns | 0 B |
| Truncated before the final brace | 668.1 ns | 622.6 ns | 0 B |
| Trailing garbage | 689.8 ns | 660.2 ns | 0 B |
| Trailing second object | 686.9 ns | 659.0 ns | 0 B |
| Bad UTF-8 (`FF`) | 72.4 ns | 52.9 ns | 0 B |
| Bad UTF-8 (overlong `C0 AF`) | 72.7 ns | 54.9 ns | 0 B |
| Depth 33 | 468.9 ns | 436.7 ns | 0 B |
| Depth 1,000 | 535.5 ns | 474.7 ns | 0 B |
| Batch of 100, error in the last item | 26.53 µs | 24.72 µs | 0 B |

## Rebased build: `Events` (mean)

| Case | Time | Allocated |
| --- | --- | --- |
| Disabled `IsEnabled` | 0.006 ns | 0 B |
| Disabled `Emit` | 1.37 ns | 0 B |
| No-op sink, Warning, delivered | 40.9 ns | 0 B |
| No-op sink, Error | 38.4 ns | 0 B |
| No-op sink, Warning, rate-limited | 24.7 ns | 0 B |

## Old base (`f87fc0b`) for comparison

The old-base run measured every suite. The rebased build is 1% to 10% faster on the library rows, partly because the old-base run saw more foreign load (for example `eth_call` span 742.8 ns, 3.21 ×; batch of 100 span 31.0 µs; truncated mid-string 648.7 ns; no-op sink Warning 42.4 ns; disabled `Emit` 1.43 ns). The verdicts are the same on both bases.

`Baselines` and `Tokeniser` were measured on the old base only. Neither depends on code that `270a28d` changed: the baselines use only `System.Text.Json`, and `JsonTokenizer.cs` is unchanged.

| Baseline (old base) | Mean | Allocated |
| --- | --- | --- |
| `Utf8.IsValid` + reader walk, `eth_call` | 233.7 ns | 0 B |
| `JsonDocument.Parse`, `eth_call` | 375.7 ns | 72 B |
| `JsonSerializer` (source generated), `eth_call` | 971.7 ns | 960 B |
| Reader walk catching `JsonException`, truncated | 3.93 µs | 896 B |
| Reader walk catching `JsonException`, deep nesting | 4.14 µs | 1,168 B |

| Tokeniser (old base) | Reader walk | Tokeniser walk | Ratio |
| --- | --- | --- | --- |
| `eth_call` | 267.4 ns | 210.9 ns | 0.79 |
| Raw tx 4 MiB | 166.8 µs | 164.8 µs | 0.99 |
| Batch of 100 | 10.17 µs | 8.39 µs | 0.83 |
| Malformed, truncated mid-string | 4.75 µs | 188.7 ns | 0.04 |
| Malformed, 4 MiB with the error at the end | 164.0 µs | 206.5 µs | 1.26 |
