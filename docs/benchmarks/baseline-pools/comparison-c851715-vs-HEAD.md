
### PoolBenchmarks

| Method | Threads | GapNs | c851715 (A1 / A2) | HEAD (C1 / C2) | c851715 mean ± err | HEAD mean ± err | change | B/op c851715 → HEAD |
|---|---|---|---|---|---|---|---|---|
| StateCycle | 1 | 0 | 22.0 ns / 22.0 ns | 51.1 ns / 51.4 ns | 22.0 ns ± 0.2 ns | 51.2 ns ± 0.4 ns | +132.9% | 0 B → 0 B |
| SmallBufferCycle | 1 | 0 | 14.4 ns / 14.3 ns | 44.7 ns / 45.8 ns | 14.4 ns ± 0.1 ns | 45.3 ns ± 0.5 ns | +214.5% | 0 B → 0 B |
| LargeBufferCycle | 1 | 0 | 20.6 ns / 21.0 ns | 46.8 ns / 44.4 ns | 20.8 ns ± 0.3 ns | 45.6 ns ± 2.3 ns | +119.4% | 0 B → 0 B |
| ParseEthCall | 1 | 0 | 677.9 ns / 690.6 ns | 748.5 ns / 737.5 ns | 684.3 ns ± 12.5 ns | 743.0 ns ± 13.5 ns | +8.6% | 0 B → 0 B |
| StateCycle | 1 | 1500 | 1,581.3 ns / 1,586.6 ns | 1,604.1 ns / 1,607.5 ns | 1,583.9 ns ± 7.6 ns | 1,605.8 ns ± 9.7 ns | +1.4% | 0 B → 0 B |
| SmallBufferCycle | 1 | 1500 | 1,569.2 ns / 1,569.0 ns | 1,600.6 ns / 1,597.2 ns | 1,569.1 ns ± 3.9 ns | 1,598.9 ns ± 6.5 ns | +1.9% | 0 B → 0 B |
| LargeBufferCycle | 1 | 1500 | 1,581.2 ns / 1,581.9 ns | 1,597.5 ns / 1,600.0 ns | 1,581.5 ns ± 4.6 ns | 1,598.7 ns ± 4.9 ns | +1.1% | 0 B → 0 B |
| ParseEthCall | 1 | 1500 | 2,231.6 ns / 2,282.6 ns | 2,325.2 ns / 2,326.3 ns | 2,257.1 ns ± 14.7 ns | 2,325.7 ns ± 23.6 ns | +3.0% | 0 B → 0 B |
| StateCycle | 16 | 0 | 4,253.7 ns / 5,282.6 ns | 1,257.1 ns / 1,214.5 ns | 4,768.1 ns ± 58.5 ns | 1,235.8 ns ± 21.5 ns | -74.1% | 179 B → 0 B |
| SmallBufferCycle | 16 | 0 | 1,571.7 ns / 1,571.2 ns | 1,921.8 ns / 1,858.2 ns | 1,571.4 ns ± 13.6 ns | 1,890.0 ns ± 14.4 ns | +20.3% | 0 B → 0 B |
| LargeBufferCycle | 16 | 0 | 4,710.5 ns / 4,590.4 ns | 2,084.9 ns / 1,934.5 ns | 4,650.4 ns ± 280.9 ns | 2,009.7 ns ± 24.4 ns | -56.8% | 65187 B → 0 B |
| ParseEthCall | 16 | 0 | 5,190.4 ns / 5,329.1 ns | 3,359.2 ns / 3,241.6 ns | 5,259.7 ns ± 138.3 ns | 3,300.4 ns ± 158.2 ns | -37.3% | 571 B → 0 B |
| StateCycle | 16 | 1500 | 4,144.0 ns / 4,723.2 ns | 3,142.4 ns / 3,054.3 ns | 4,433.6 ns ± 85.3 ns | 3,098.3 ns ± 192.0 ns | -30.1% | 71 B → 0 B |
| SmallBufferCycle | 16 | 1500 | 2,885.5 ns / 2,963.0 ns | 3,397.7 ns / 3,367.9 ns | 2,924.3 ns ± 175.3 ns | 3,382.8 ns ± 183.8 ns | +15.7% | 0 B → 0 B |
| LargeBufferCycle | 16 | 1500 | 7,034.4 ns / 7,849.0 ns | 3,638.0 ns / 3,623.4 ns | 7,441.7 ns ± 270.1 ns | 3,630.7 ns ± 102.7 ns | -51.2% | 71697 B → 0 B |
| ParseEthCall | 16 | 1500 | 5,306.0 ns / 5,954.1 ns | 5,428.9 ns / 5,832.2 ns | 5,630.0 ns ± 190.1 ns | 5,630.6 ns ± 586.5 ns | +0.0% | 203 B → 0 B |

### PoolPathParseBenchmarks

| Method | Payload | c851715 (A1 / A2) | HEAD (C1 / C2) | c851715 mean ± err | HEAD mean ± err | change | B/op c851715 → HEAD |
|---|---|---|---|---|---|---|---|
| ReaderWalk | EthBlockNumber | 89.3 ns / 89.4 ns | 86.9 ns / 87.9 ns | 89.4 ns ± 1.1 ns | 87.4 ns ± 1.3 ns | -2.2% | 0 B → 0 B |
| Span | EthBlockNumber | 369.8 ns / 370.6 ns | 419.9 ns / 429.5 ns | 370.2 ns ± 6.7 ns | 424.7 ns ± 5.6 ns | +14.7% | 0 B → 0 B |
| Borrowed | EthBlockNumber | 334.7 ns / 343.9 ns | 380.6 ns / 388.1 ns | 339.3 ns ± 5.5 ns | 384.3 ns ± 4.6 ns | +13.3% | 0 B → 0 B |
| StreamAsync | EthBlockNumber | 609.9 ns / 605.1 ns | 666.7 ns / 674.0 ns | 607.5 ns ± 8.7 ns | 670.4 ns ± 7.6 ns | +10.4% | 0 B → 0 B |
| ReaderWalk | EthCall | 230.3 ns / 231.0 ns | 230.3 ns / 233.4 ns | 230.7 ns ± 3.7 ns | 231.8 ns ± 2.9 ns | +0.5% | 0 B → 0 B |
| Span | EthCall | 704.0 ns / 726.3 ns | 765.3 ns / 757.5 ns | 715.2 ns ± 11.5 ns | 761.4 ns ± 9.3 ns | +6.5% | 0 B → 0 B |
| Borrowed | EthCall | 656.7 ns / 667.3 ns | 713.2 ns / 691.5 ns | 662.0 ns ± 7.9 ns | 702.3 ns ± 12.4 ns | +6.1% | 0 B → 0 B |
| StreamAsync | EthCall | 944.7 ns / 928.4 ns | 1,003.2 ns / 1,003.3 ns | 936.5 ns ± 14.1 ns | 1,003.2 ns ± 20.5 ns | +7.1% | 0 B → 0 B |
| ReaderWalk | RawTx4MiB | 154.70 µs / 155.44 µs | 153.05 µs / 156.69 µs | 155.07 µs ± 2,783.8 ns | 154.87 µs ± 2,916.2 ns | -0.1% | 0 B → 0 B |
| Span | RawTx4MiB | 393.73 µs / 393.92 µs | 396.66 µs / 392.54 µs | 393.82 µs ± 3,858.6 ns | 394.60 µs ± 4,589.7 ns | +0.2% | 0 B → 0 B |
| Borrowed | RawTx4MiB | 154.98 µs / 155.71 µs | 155.51 µs / 156.49 µs | 155.35 µs ± 2,549.6 ns | 156.00 µs ± 2,125.3 ns | +0.4% | 0 B → 0 B |
| StreamAsync | RawTx4MiB | 664.08 µs / 636.30 µs | 643.15 µs / 643.06 µs | 650.19 µs ± 11.03 µs | 643.11 µs ± 12.24 µs | -1.1% | 1 B → 1 B |
| ReaderWalk | Batch100 | 8,728.9 ns / 8,733.0 ns | 8,611.6 ns / 8,812.7 ns | 8,731.0 ns ± 149.8 ns | 8,712.2 ns ± 119.9 ns | -0.2% | 0 B → 0 B |
| Span | Batch100 | 30.65 µs / 30.37 µs | 29.14 µs / 30.15 µs | 30.51 µs ± 644.6 ns | 29.64 µs ± 418.8 ns | -2.8% | 0 B → 0 B |
| Borrowed | Batch100 | 30.47 µs / 29.37 µs | 29.74 µs / 29.68 µs | 29.92 µs ± 488.3 ns | 29.71 µs ± 479.1 ns | -0.7% | 0 B → 0 B |
| StreamAsync | Batch100 | 30.11 µs / 30.27 µs | 29.33 µs / 30.28 µs | 30.19 µs ± 394.4 ns | 29.81 µs ± 438.0 ns | -1.3% | 0 B → 0 B |
