```

BenchmarkDotNet v0.15.8, Linux
x64 development machine, 16 logical cores
.NET SDK 10.0.115
  [Host] : .NET 10.0.15 (10.0.15, 10.0.1526.53008), X64 RyuJIT x86-64-v3
  P1     : .NET 10.0.15 (10.0.15, 10.0.1526.53008), X64 RyuJIT x86-64-v3

Job=P1  IterationCount=20  IterationTime=250ms  
LaunchCount=1  WarmupCount=6  

```
| Method      | Payload        | Mean          | Error         | StdDev        | Median        | P95           | Ratio | RatioSD | Allocated | Alloc Ratio |
|------------ |--------------- |--------------:|--------------:|--------------:|--------------:|--------------:|------:|--------:|----------:|------------:|
| **ReaderWalk**  | **EthBlockNumber** |      **86.87 ns** |      **1.344 ns** |      **1.548 ns** |      **86.70 ns** |      **89.39 ns** |  **1.00** |    **0.02** |         **-** |          **NA** |
| Span        | EthBlockNumber |     419.92 ns |      5.608 ns |      6.459 ns |     421.45 ns |     428.04 ns |  4.84 |    0.11 |         - |          NA |
| Borrowed    | EthBlockNumber |     380.56 ns |      4.497 ns |      4.999 ns |     381.81 ns |     385.79 ns |  4.38 |    0.09 |         - |          NA |
| StreamAsync | EthBlockNumber |     666.74 ns |      7.562 ns |      8.405 ns |     667.67 ns |     679.14 ns |  7.68 |    0.16 |         - |          NA |
|             |                |               |               |               |               |               |       |         |           |             |
| **ReaderWalk**  | **EthCall**        |     **230.28 ns** |      **2.801 ns** |      **2.997 ns** |     **230.38 ns** |     **235.64 ns** |  **1.00** |    **0.02** |         **-** |          **NA** |
| Span        | EthCall        |     765.31 ns |      9.270 ns |     10.675 ns |     766.26 ns |     777.83 ns |  3.32 |    0.06 |         - |          NA |
| Borrowed    | EthCall        |     713.20 ns |     12.369 ns |     14.244 ns |     714.28 ns |     732.79 ns |  3.10 |    0.07 |         - |          NA |
| StreamAsync | EthCall        |   1,003.22 ns |     12.746 ns |     14.678 ns |   1,005.05 ns |   1,023.31 ns |  4.36 |    0.08 |         - |          NA |
|             |                |               |               |               |               |               |       |         |           |             |
| **ReaderWalk**  | **RawTx4MiB**      | **153,052.65 ns** |  **1,425.666 ns** |  **1,641.799 ns** | **152,588.38 ns** | **155,441.94 ns** |  **1.00** |    **0.01** |         **-** |          **NA** |
| Span        | RawTx4MiB      | 396,655.92 ns |  4,589.659 ns |  5,285.459 ns | 396,127.03 ns | 406,052.39 ns |  2.59 |    0.04 |         - |          NA |
| Borrowed    | RawTx4MiB      | 155,505.22 ns |  1,132.216 ns |  1,211.458 ns | 155,366.68 ns | 157,614.67 ns |  1.02 |    0.01 |         - |          NA |
| StreamAsync | RawTx4MiB      | 643,152.92 ns | 12,235.258 ns | 13,091.589 ns | 643,753.68 ns | 657,077.80 ns |  4.20 |    0.09 |       1 B |          NA |
|             |                |               |               |               |               |               |       |         |           |             |
| **ReaderWalk**  | **Batch100**       |   **8,611.59 ns** |     **93.581 ns** |    **104.015 ns** |   **8,604.44 ns** |   **8,776.98 ns** |  **1.00** |    **0.02** |         **-** |          **NA** |
| Span        | Batch100       |  29,144.43 ns |    369.548 ns |    425.572 ns |  29,207.44 ns |  29,702.06 ns |  3.38 |    0.06 |         - |          NA |
| Borrowed    | Batch100       |  29,738.16 ns |    479.131 ns |    551.768 ns |  29,833.39 ns |  30,323.17 ns |  3.45 |    0.07 |         - |          NA |
| StreamAsync | Batch100       |  29,331.39 ns |    438.012 ns |    504.415 ns |  29,254.97 ns |  30,168.02 ns |  3.41 |    0.07 |         - |          NA |
