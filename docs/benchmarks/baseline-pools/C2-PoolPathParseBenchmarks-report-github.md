```

BenchmarkDotNet v0.15.8, Linux
x64 development machine, 16 logical cores
.NET SDK 10.0.115
  [Host] : .NET 10.0.15 (10.0.15, 10.0.1526.53008), X64 RyuJIT x86-64-v3
  P1     : .NET 10.0.15 (10.0.15, 10.0.1526.53008), X64 RyuJIT x86-64-v3

Job=P1  IterationCount=20  IterationTime=250ms  
LaunchCount=1  WarmupCount=6  

```
| Method      | Payload        | Mean          | Error        | StdDev       | Median        | P95           | Ratio | RatioSD | Allocated | Alloc Ratio |
|------------ |--------------- |--------------:|-------------:|-------------:|--------------:|--------------:|------:|--------:|----------:|------------:|
| **ReaderWalk**  | **EthBlockNumber** |      **87.92 ns** |     **1.001 ns** |     **1.112 ns** |      **87.90 ns** |      **89.71 ns** |  **1.00** |    **0.02** |         **-** |          **NA** |
| Span        | EthBlockNumber |     429.50 ns |     3.303 ns |     3.534 ns |     429.60 ns |     434.03 ns |  4.89 |    0.07 |         - |          NA |
| Borrowed    | EthBlockNumber |     388.08 ns |     4.568 ns |     5.260 ns |     388.84 ns |     396.36 ns |  4.41 |    0.08 |         - |          NA |
| StreamAsync | EthBlockNumber |     674.05 ns |     6.443 ns |     7.419 ns |     673.84 ns |     683.23 ns |  7.67 |    0.13 |         - |          NA |
|             |                |               |              |              |               |               |       |         |           |             |
| **ReaderWalk**  | **EthCall**        |     **233.41 ns** |     **2.944 ns** |     **3.390 ns** |     **233.11 ns** |     **238.89 ns** |  **1.00** |    **0.02** |         **-** |          **NA** |
| Span        | EthCall        |     757.55 ns |     8.336 ns |     9.600 ns |     756.60 ns |     770.96 ns |  3.25 |    0.06 |         - |          NA |
| Borrowed    | EthCall        |     691.48 ns |     7.812 ns |     8.023 ns |     691.08 ns |     707.34 ns |  2.96 |    0.05 |         - |          NA |
| StreamAsync | EthCall        |   1,003.27 ns |    20.518 ns |    23.629 ns |   1,002.12 ns |   1,040.42 ns |  4.30 |    0.12 |         - |          NA |
|             |                |               |              |              |               |               |       |         |           |             |
| **ReaderWalk**  | **RawTx4MiB**      | **156,685.30 ns** | **2,916.189 ns** | **3,241.337 ns** | **157,089.87 ns** | **162,255.10 ns** |  **1.00** |    **0.03** |         **-** |          **NA** |
| Span        | RawTx4MiB      | 392,537.02 ns | 4,236.333 ns | 4,878.567 ns | 390,328.62 ns | 401,616.35 ns |  2.51 |    0.06 |         - |          NA |
| Borrowed    | RawTx4MiB      | 156,494.87 ns | 2,125.267 ns | 2,447.461 ns | 155,735.90 ns | 160,722.47 ns |  1.00 |    0.03 |         - |          NA |
| StreamAsync | RawTx4MiB      | 643,062.35 ns | 5,653.987 ns | 5,552.972 ns | 644,076.35 ns | 651,459.69 ns |  4.11 |    0.09 |       1 B |          NA |
|             |                |               |              |              |               |               |       |         |           |             |
| **ReaderWalk**  | **Batch100**       |   **8,812.74 ns** |   **119.937 ns** |   **138.119 ns** |   **8,779.63 ns** |   **9,007.78 ns** |  **1.00** |    **0.02** |         **-** |          **NA** |
| Span        | Batch100       |  30,145.36 ns |   418.786 ns |   482.275 ns |  30,186.18 ns |  30,766.76 ns |  3.42 |    0.07 |         - |          NA |
| Borrowed    | Batch100       |  29,679.68 ns |   402.248 ns |   463.229 ns |  29,641.68 ns |  30,462.33 ns |  3.37 |    0.07 |         - |          NA |
| StreamAsync | Batch100       |  30,282.71 ns |   420.487 ns |   467.370 ns |  30,297.10 ns |  30,962.31 ns |  3.44 |    0.07 |         - |          NA |
