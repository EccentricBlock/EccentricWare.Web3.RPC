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
| **StateCycle**       | **1**       | **0**     |    **51.11 ns** |   **0.359 ns** |   **0.400 ns** |    **51.07 ns** |    **51.74 ns** |         **-** |
| SmallBufferCycle | 1       | 0     |    44.74 ns |   0.439 ns |   0.506 ns |    44.62 ns |    45.61 ns |         - |
| LargeBufferCycle | 1       | 0     |    46.82 ns |   2.266 ns |   2.609 ns |    45.32 ns |    49.80 ns |         - |
| ParseEthCall     | 1       | 0     |   748.52 ns |   9.914 ns |  10.608 ns |   750.09 ns |   768.36 ns |         - |
| **StateCycle**       | **1**       | **1500**  | **1,604.09 ns** |   **4.368 ns** |   **4.673 ns** | **1,603.47 ns** | **1,611.23 ns** |         **-** |
| SmallBufferCycle | 1       | 1500  | 1,600.61 ns |   6.454 ns |   7.432 ns | 1,600.81 ns | 1,611.78 ns |         - |
| LargeBufferCycle | 1       | 1500  | 1,597.45 ns |   3.710 ns |   4.273 ns | 1,596.27 ns | 1,603.06 ns |         - |
| ParseEthCall     | 1       | 1500  | 2,325.21 ns |  20.220 ns |  23.286 ns | 2,320.04 ns | 2,364.76 ns |         - |
| **StateCycle**       | **16**      | **0**     | **1,257.09 ns** |  **15.396 ns** |  **17.113 ns** | **1,257.83 ns** | **1,282.63 ns** |         **-** |
| SmallBufferCycle | 16      | 0     | 1,921.76 ns |  14.353 ns |  15.357 ns | 1,922.14 ns | 1,946.95 ns |         - |
| LargeBufferCycle | 16      | 0     | 2,084.89 ns |  24.428 ns |  28.132 ns | 2,087.18 ns | 2,119.00 ns |         - |
| ParseEthCall     | 16      | 0     | 3,359.18 ns | 158.220 ns | 182.206 ns | 3,364.90 ns | 3,624.68 ns |         - |
| **StateCycle**       | **16**      | **1500**  | **3,142.41 ns** | **191.970 ns** | **221.073 ns** | **3,184.33 ns** | **3,443.21 ns** |         **-** |
| SmallBufferCycle | 16      | 1500  | 3,397.73 ns | 183.803 ns | 211.667 ns | 3,375.91 ns | 3,676.80 ns |         - |
| LargeBufferCycle | 16      | 1500  | 3,638.00 ns | 102.722 ns | 114.175 ns | 3,609.82 ns | 3,844.64 ns |         - |
| ParseEthCall     | 16      | 1500  | 5,428.91 ns | 168.523 ns | 187.313 ns | 5,366.64 ns | 5,764.38 ns |         - |
