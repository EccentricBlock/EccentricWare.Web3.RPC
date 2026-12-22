# Pool baseline (contention-free pools)

BenchmarkDotNet results for the contention-free pools (committed as `2d9fb2a`), kept as the baseline for the next change. In the tables, "HEAD" means the measured commit `156c77c` (tree identical to `2d9fb2a`).

| Item | Value |
| --- | --- |
| Commit measured | `156c77c`, a work-in-progress commit whose tree is identical to `2d9fb2a` (`git diff 156c77c 2d9fb2a` is empty) |
| Compared against | `c851715` (before the pool work), same benchmark sources |
| Benchmark sources | `EccentricWare.Web3.RPC.Benchmarks` at `1cbc068`: `PoolBenchmarks` (StateCycle, SmallBufferCycle, LargeBufferCycle, ParseEthCall; 1 and 16 threads; tight and 1,500 ns gap) and `PoolPathParseBenchmarks` (§18: eth_blockNumber, eth_call, batch of 100, 4 MiB raw transaction; span, borrowed, stream, against the reader-walk baseline) |
| Job | `P1`: 1 launch, 6 warm-up, 20 × 250 ms iterations, MemoryDiagnoser, median and P95 |
| Date | 2026-12-08, 00:00 to 00:18 UTC |
| Order | Interleaved A1 (c851715), C1 (HEAD), A2 (c851715), C2 (HEAD), each launch gated on a 1-minute load ≤ 1.5 |
| Machine | x64 development machine, 16 logical cores |
| OS | Linux |
| Runtime | .NET SDK 10.0.115, .NET 10.0.15 (X64 RyuJIT x86-64-v3), BenchmarkDotNet 0.15.8 |

## Load at each launch (1-minute, 5-minute, 15-minute)

| Launch | Variant | At start | At end | Highest 1-minute load sampled during the run |
| --- | --- | --- | --- | --- |
| A1 | c851715 | 0.01, 0.06, 1.19 | 1.48, 1.39, 1.50 | 4.87 |
| C1 | HEAD | 1.48, 1.39, 1.50 | 1.45, 1.88, 1.71 | 5.29 |
| A2 | c851715 | 1.45, 1.88, 1.71 | 1.45, 2.15, 1.92 | 4.48 |
| C2 | HEAD | 1.45, 2.15, 1.92 | 1.71, 2.44, 2.14 | 5.95 |

The load during each run comes from the benchmark's own 16-thread rows and is similar for both variants; the
pool-free `ReaderWalk` rows agree within ±2.2% between variants.

## Files

- `C1-*` and `C2-*`: the BenchmarkDotNet reports (GitHub Markdown and CSV) for the two HEAD launches.
- `comparison-c851715-vs-HEAD.md`: both variants side by side, each the mean of its two launches ± the larger error.
