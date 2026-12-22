```

BenchmarkDotNet v0.15.8, Linux
x64 development machine, 16 logical cores
.NET SDK 10.0.115
  [Host] : .NET 10.0.15 (10.0.15, 10.0.1526.53008), X64 RyuJIT x86-64-v3
  P1     : .NET 10.0.15 (10.0.15, 10.0.1526.53008), X64 RyuJIT x86-64-v3

Job=P1  IterationCount=20  IterationTime=250ms  
LaunchCount=1  WarmupCount=6  

```
| Method           | Threads | GapNs | Mean        | Error      | StdDev     | Median      | P95         | Allocated |
|----------------- |-------- |------ |------------:|-----------:|-----------:|------------:|------------:|----------:|
| **StateCycle**       | **1**       | **0**     |    **51.39 ns** |   **0.417 ns** |   **0.480 ns** |    **51.47 ns** |    **51.93 ns** |         **-** |
| SmallBufferCycle | 1       | 0     |    45.77 ns |   0.531 ns |   0.611 ns |    45.72 ns |    46.52 ns |         - |
| LargeBufferCycle | 1       | 0     |    44.42 ns |   0.480 ns |   0.552 ns |    44.23 ns |    45.43 ns |         - |
| ParseEthCall     | 1       | 0     |   737.55 ns |  13.461 ns |  14.404 ns |   737.59 ns |   759.44 ns |         - |
| **StateCycle**       | **1**       | **1500**  | **1,607.48 ns** |   **9.694 ns** |  **11.164 ns** | **1,602.99 ns** | **1,624.55 ns** |         **-** |
| SmallBufferCycle | 1       | 1500  | 1,597.21 ns |   3.500 ns |   4.031 ns | 1,596.32 ns | 1,605.49 ns |         - |
| LargeBufferCycle | 1       | 1500  | 1,599.95 ns |   4.888 ns |   5.629 ns | 1,599.59 ns | 1,609.55 ns |         - |
| ParseEthCall     | 1       | 1500  | 2,326.26 ns |  23.586 ns |  24.221 ns | 2,320.82 ns | 2,357.57 ns |         - |
| **StateCycle**       | **16**      | **0**     | **1,214.45 ns** |  **21.535 ns** |  **23.936 ns** | **1,217.12 ns** | **1,241.98 ns** |         **-** |
| SmallBufferCycle | 16      | 0     | 1,858.17 ns |  10.021 ns |  10.291 ns | 1,860.16 ns | 1,871.01 ns |         - |
| LargeBufferCycle | 16      | 0     | 1,934.54 ns |  15.443 ns |  17.165 ns | 1,935.84 ns | 1,964.62 ns |         - |
| ParseEthCall     | 16      | 0     | 3,241.55 ns | 125.371 ns | 144.378 ns | 3,251.50 ns | 3,454.22 ns |         - |
| **StateCycle**       | **16**      | **1500**  | **3,054.26 ns** | **123.704 ns** | **137.497 ns** | **3,060.99 ns** | **3,244.60 ns** |         **-** |
| SmallBufferCycle | 16      | 1500  | 3,367.88 ns | 182.016 ns | 209.610 ns | 3,385.67 ns | 3,672.25 ns |         - |
| LargeBufferCycle | 16      | 1500  | 3,623.40 ns |  94.578 ns | 105.123 ns | 3,600.97 ns | 3,813.00 ns |         - |
| ParseEthCall     | 16      | 1500  | 5,832.20 ns | 586.479 ns | 675.390 ns | 5,886.43 ns | 6,824.91 ns |         - |
