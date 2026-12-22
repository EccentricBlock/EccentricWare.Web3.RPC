# Memory and lifetime

How an envelope owns its memory, how pooling and the byte budget work, and what you must do as a consumer. This covers version 0.1.0. Checked against the source at version 0.1.0. Rationale cites the [design specification](../design-spec.md); where the code differs from text the specification marks Pending, the code wins and the last section lists the differences.

Paths are relative to `src/EccentricWare.Web3.RPC/`.

## Unified address space (§5.2)

```text
[ payload: 0 .. PayloadLength-1 ][ arena: PayloadLength .. PayloadLength+Reserved-1 ]
                                   chunk 0 | chunk 1 | dedicated chunk | chunk 2 | ...
```

- A `JsonRange` (`Core/JsonRange.cs`, 8 bytes) addresses payload and arena bytes the same way. It holds no reference, so a copied range outlives the envelope. Only the envelope can dereference it.
- `EnvelopeState.TryResolve` maps a range below `PayloadLength` to the payload and a range at or above it to one arena chunk. A range that crosses from payload into arena, or across two chunks, does not resolve, and `RpcEnvelope.Slice` throws `ArgumentOutOfRangeException`.
- A range carries no owner. A range from another envelope that happens to fit resolves silently to this envelope's bytes.
- `RpcParserLimits.Validate` enforces `MaxPayloadBytes + MaxArenaBytes < 2³⁰`, and `RpcArena.Configure` clamps the arena to the same bound again, so offset arithmetic cannot overflow `int`.
- Borrowed payloads: when `MemoryMarshal.TryGetArray` succeeds, the state keeps the array and offset. Otherwise it keeps the `ReadOnlyMemory<byte>` and guards each `Span` access with a `catch`, so `TryResolve` never throws.

## EnvelopeState and the 16-byte handle (§5.3, §5.4)

| Part | Type and member | Facts |
| --- | --- | --- |
| Handle | `RpcEnvelope` (`Core/RpcEnvelope.cs`) | `readonly struct` holding `EnvelopeState? _state` and `long _generation`: 16 bytes, asserted by `EnvelopeLifetimeTests`. Copies share the state. A `default` handle behaves like a disposed one. |
| State | `EnvelopeState` (`Buffers/EnvelopeState.cs`) | Internal, sealed. Owns the payload, the `RpcArena`, the message, field, fact, error-offset and error-in-member-name tables, the `RequestWalkScratch` and the `StreamReadOperation`. |
| Inline tables | `SpillTable<T, TInline>` | 1 message, 24 fields, 4 facts and 1 error offset live inside the state. Larger tables spill to `PooledList<T>`. A single call rents only its payload. A state that goes back to the pool keeps each spilled array of at most 128 KiB for its next tenant, within a 32 MiB total for all pooled states of one `RpcBufferPool` (`MaxRetainedTableBytes`, `TableRetentionLimit`). A larger array, or one past the total, goes back to `ArrayPool<T>.Shared`. A dropped or finalised state returns all its tables. |
| State pool | `BoundedObjectPool<EnvelopeState>` via `RpcBufferPool.EnvelopeStates` | Exact, lock-free pool. Its slots are split across min(`ProcessorCount`, capacity) stripes, each with two stacks of slot indexes (`Full` and `Free`); a thread works on its home stripe first, then the others. `TryRent` misses only when every stripe was empty at one instant (a double collect of the stack heads confirms it), so `EnvelopeState.Rent` then allocates one state. `Return` drops the state, and calls `SuppressFinalizer`, only when every slot is taken. Nothing blocks or spins on another thread. The same pool type serves every byte-array class. |
| Capacity | `RpcBufferPool.EnvelopeStateCapacity` | Default `4 × Environment.ProcessorCount`, range 1 to 1,048,576. The pool is created on first use. |

The pool does not detect one object returned twice: two renters would then share it. Envelope states are protected by their lease (see below). Byte arrays rely on each library release path returning an array once, and consumers cannot return arrays directly.

Fields (`RpcField`) and facts (`RpcFact`) have their final layouts, but nothing fills those tables until P3.

## Generation checks and the seqlock (§5.3, R6)

Every member except `IsValid`, `Dispose` and the equality members calls `Enter` first: it reads `state.Generation` with `Volatile.Read` (no tearing on 32-bit) and throws `ObjectDisposedException` on a mismatch, in Release builds too.

| Member group | Protection |
| --- | --- |
| By-value: the indexer, `TryGetField`, `TryGetParam`, `GetMessageError`, `TryGetIdInt64`, `CopyTo`, and the properties `Status`, `Flags`, `Protocol`, `Direction`, `Transport`, `ExchangeId`, `IsBatch`, `Count`, `PayloadLength` | Seqlock. `Enter` checks, the member copies through the non-throwing `EnvelopeState.TryRead*` and `TryResolve`, then `Exit` issues `Interlocked.MemoryBarrier` (needed on ARM64) and checks again. A stale handle never returns recycled data, even under concurrent misuse: the call throws instead. |
| `CopyTo` | As above. If the state was recycled mid-copy, it wipes the bytes it wrote into the caller's writer before throwing, and it advances the writer only after the second check. |
| Spans and references: `GetPayload`, `Slice`, `GetFields`, `GetMethodName`, `GetIdToken`, `GetRef` | Checked when you take them (`GetPayload` also checks again after reading, so a recycle during the call throws). A span taken before `Dispose` points into returned (cleared or poisoned) buffers afterwards. C# cannot prevent this, and under a concurrent `Dispose` the span can show another request's bytes. |

## Dispose and the finaliser

- **Dispose.** `RpcEnvelope.Dispose` runs `Interlocked.CompareExchange(ref state.Generation, _generation + 1, _generation)`. Only the thread that wins the swap calls `EnvelopeState.ReleaseAndReturn`, so double and concurrent disposal are safe and disposing a `default` handle does nothing. The 64-bit generation does not wrap in practice.
- **Lease.** Every release of a state claims its lease by compare-and-swap before it touches anything: the winner of the dispose swap, an internal recycle, and the finaliser. A second claim on the same lease, which only a bug can cause, is ignored and counted (`DuplicateStateReleases`, an internal test counter), so a state is released and pooled at most once per rent. `Rent` reopens the lease, so the guard holds only until the state is rented again. The callers close that gap: a handle's dispose is a compare-and-swap on its own generation, and a stream read's `GetResult` claims its recycle against its own value-task version.
- **Release order.** `ReleaseResources` detaches each buffer before returning it, attempts every return even if a supplied pool throws, resets the tables and scalar state, and rethrows the first exception at the end. Only a clean release puts the state back in the pool; after a throwing return the state's kept tables go back first and the state is left for the GC.
- **No handle issued.** The in-memory overloads rent the payload before the state, so an ingest refusal never touches a state. When the walk ends in `PayloadEmpty` or `ResourceExhausted`, or throws (a library bug or a faulting clock), `RpcParser` recycles the state (`EnvelopeState.Recycle`), which increments the generation and releases it. A failed stream read releases its state inside `StreamReadOperation`. The caller gets a `default` envelope.
- **Finaliser.** `~EnvelopeState` handles a leaked envelope: it claims the lease, increments the generation, releases any quarantined stream buffer, returns every buffer and releases the budget charge. Without it a leak would hold budget for good. It never returns the state to the pool, so a leak costs one allocation on a later pool miss. Pooled states stay reachable from the pool, so the finaliser never runs in steady state; dropped states suppress it. `PooledBufferWriter` has the same kind of finaliser.
- **Resurrection.** If a consumer object's own finaliser disposes the envelope it holds, the state may already be queued for finalisation, and pooling it would let that queued finaliser release the next tenant's buffers. The state holds a short weak reference to itself; the collector clears it when it finds the state unreachable. A release or rent that finds it cleared releases the state's resources, suppresses its finaliser and drops the state instead of pooling it. The library tolerates this at the cost of one state allocation; dispose from ordinary code (rule 9 below).

```mermaid
stateDiagram-v2
  [*] --> Pooled: returned with room in the pool
  [*] --> Populating: pool empty, new EnvelopeState
  Pooled --> Populating: EnvelopeState.Rent
  Populating --> Live: CreateEnvelope, generation g
  Populating --> Released: EnvelopeState.Recycle (PayloadEmpty, ResourceExhausted, walk fault)
  Populating --> Quarantined: stream ignored cancellation at the deadline
  Quarantined --> Released: late read returns and caller took the result
  Quarantined --> Finalised: stream unreachable
  Live --> Released: Dispose wins CAS, g to g+1
  Live --> Finalised: handle leaked, state unreachable
  Released --> Pooled: BoundedObjectPool.Return with room
  Released --> Dropped: pool full or resurrected state, SuppressFinalizer
  Dropped --> [*]: collected by the GC
  Finalised --> [*]: buffers and budget returned
```

## Rent, parse, dispose, re-pool

```mermaid
sequenceDiagram
  autonumber
  participant C as Consumer
  participant P as RpcParser
  participant R as RpcPayloadReader
  participant B as RpcBufferPool
  participant S as EnvelopeState
  participant W as RpcRequestWalk
  C->>P: TryParseRequest(utf8, context)
  P->>R: Read
  R->>B: TryRent(payload length), charge array length
  R->>S: EnvelopeState.Rent (pool hit, or new on miss)
  R->>S: AttachRentedPayload (arena base = payload length)
  P->>W: walk with JsonTokenizer
  W->>B: TryRent arena chunks and duplicate-key growth (budgeted)
  W-->>P: RpcParseError (status, offset)
  P->>S: CreateEnvelope
  P-->>C: status + RpcEnvelope(state, g)
  C->>S: reads (seqlock: check, copy, check)
  C->>S: Dispose: CAS Generation g to g+1
  S->>B: Return payload and chunks (clear or poison, release charge)
  S->>B: EnvelopeStates.Return (or drop when full)
```

## RpcBufferPool (`Buffers/RpcBufferPool.cs`, §5.5)

The constructor arguments, defaults and ranges are in [configuration.md](configuration.md#rpcbufferpool); each argument except `smallPool` has a matching property (`maxOutstandingBytes` → `MaxOutstandingBytes`).

- **Budget.** `maxOutstandingBytes` is charged by `array.Length`, not the requested length: a 5,000-byte rent charges 8,192. With a budget set, a compare-and-swap loop makes check and charge atomic; without one, each rent and return is one `Interlocked.Add`. A refusal leaves `OutstandingBytes` unchanged.
- **Small pool** (`SmallBufferPool`): rents up to 1 MiB come from `smallPool` if you supply one, otherwise from a pool the `RpcBufferPool` owns. That default pool has one exact, striped pool (the type behind the state pool) per power-of-two class from 16 bytes to 1 MiB. With C = `EnvelopeStateCapacity`, a class keeps at most `max(C, min(4C, 4 MiB / length))` arrays, so every class keeps at least one buffer per pooled state: C live envelopes reuse their buffers whatever the payload size. A miss allocates a zeroed array of the class length, so a new array never exposes old process memory. It never trims: retained memory is the historical peak of buffers live at the same time, and an adversary who drives the pool to a peak once keeps that retention for the pool's lifetime. Worst-case retention is 136 MiB at C = 64 (the default on 16 cores), 520 MiB at C = 256, 1,032 MiB at C = 512 and 2,056 MiB at C = 1,024. With a budget, the default small pool never keeps more than `maxOutstandingBytes`; a return that would pass it drops the array. A supplied pool keeps its own retention, and it keeps the zero-allocation guarantee only if its rents never allocate while it holds a buffer of the size asked for: `ArrayPool<byte>.Create` pools qualify, `ArrayPool<byte>.Shared` does not.
- **Large pool** (`LargeBufferPool`): rents above 1 MiB round up to a power of two from 2 MiB to 1 GiB. A rent above 1 GiB is refused. A miss allocates a fresh, zeroed array. Classes above `maxRetainedBufferBytes` are allocated per rent and dropped on return, so raise it if you raise a limit above 32 MiB.
- **Misses and drops.**

  | Event | Result |
  | --- | --- |
  | State-pool miss | `EnvelopeState.Rent` allocates one state, with its arena and weak self-reference. Its walk scratch and stream-read operation follow on first use. |
  | Byte-pool miss | One zeroed array of the class length. |
  | Return to a full class or full state pool | The array or state is dropped for the GC. A dropped state calls `SuppressFinalizer` and returns its tables. |
  | Second release of one state | Ignored and counted by the lease (above). |
  | Table beyond retention | Rented from `ArrayPool<T>.Shared`, which is not exact under contention, so the zero-allocation guarantee excludes it. |
  | Refused rent | The status under Refusals below, with `OutstandingBytes` unchanged. |
- **Poisoning.** When the AppContext switch `EccentricWare.Web3.RPC.PoisonReturnedBuffers` is on, `Return` fills the whole array with `0xDB` instead of clearing it. The switch defaults to on in Debug builds of the library and off in Release; each pool reads it once, at construction. The test and fuzz projects set it on through `RuntimeHostConfigurationOption`.
- **Refusals.** Ingest gives `ResourceExhausted` with a `default` envelope. In the walk, a refused arena chunk or duplicate-key growth gives message status `ArenaExhausted`; a refused batch-id buffer gives payload `ResourceExhausted` with a `default` envelope. The library's `Try*` writers return `RpcWriteStatus.ResourceExhausted` when their output is a `PooledBufferWriter` (any other `IBufferWriter<byte>` passes its own exceptions through); `PooledBufferWriter.GetSpan` itself throws `InsufficientMemoryException`, because `IBufferWriter<T>` has no failure channel. Every walk refusal fires event 1006.
- **Outside the budget:** `EnvelopeState` objects, `PooledList<T>` table arrays (parser limits bound them), duplicate-key baselines, walk bookkeeping, the batch-id hash tables and the memory the pools retain. The default small pool caps its own retention by the budget separately; the [specification](../design-spec.md#58-memory-bound) gives the total bound.

## RpcArena chunking (`Buffers/RpcArena.cs`)

| Rule | Value |
| --- | --- |
| Regular chunks | 4 KiB, doubling up to 256 KiB. A first item larger than the next size starts from its own power of two. |
| Dedicated chunk | An item over 64 KiB gets a chunk of exactly its length; later small items keep filling the current regular chunk. Every chunk is rented as an array rounded up to a power of two and charged at that length. |
| Address space | Each chunk owns a virtual block as long as its capacity, so chunks never overlap or move. Spans stay valid until `Dispose`. |
| Lookup | `TryResolve` binary-searches the chunk table and accepts a range only inside one chunk's committed bytes. It never throws, even under a concurrent recycle. |
| Writes | Two-phase: `Reserve` then `Commit`, so an unescaper can reserve the raw length and keep the shorter result. `HighWater` tracks every byte handed out, so the return clears uncommitted writes too. |
| Limit | `Reserved` (the sum of chunk capacities) may not pass `MaxArenaBytes` (8 MiB for requests). The unused tail of each abandoned chunk counts, so usable bytes can be up to about a quarter lower. Breaching it, or a budget refusal, gives `ArenaExhausted`. |

## What is cleared and what is not (§5.5)

| Cleared on return (or poisoned when the switch is on) | Not cleared |
| --- | --- |
| Owned payload: the payload length, or for a stream read every byte handed to the stream | Borrowed payloads: never written, cleared or returned |
| Stream growth buffers, as each is replaced | Message, field, error-offset and error-in-member-name tables (offsets only), including the arrays a pooled state keeps for its next tenant; every reader is bounded by the table's count |
| Arena chunks, up to `HighWater` | |
| The arena chunk table: `RpcArena.Chunk` holds a `byte[]`, so `PooledList<T>` zeroes its used slots on return | |
| The batch-id canonical buffer | `PooledBufferWriter` bytes written but never advanced (unless poisoning is on) |
| Duplicate-key rented arrays; baselines zeroed over the region the last object wrote (unconditional) | |
| `RequestWalkScratch.KeyScratch`, the id table and id hashes (unconditional, at walk end) | |
| The fact table (`SpillTable` with `clearOnReset: true`), from P3 | |
| `PooledBufferWriter` buffers, up to the advanced length | |
| Disposition and action payloads (from P5), transport buffers (from P6) | |

## Duplicate-key storage and frame budget (§6.1, §6.3)

`DuplicateKeySet` (`Parsing/DuplicateKeySet.cs`) holds the unescaped and folded keys of one object. `RequestWalkScratch` (`Parsing/RequestWalkScratch.cs`) decides which set serves each depth.

| Item | Bound |
| --- | --- |
| Baseline per set | `BaselineBytes` = 2,048 key bytes + 32 entries × 20 B + 64 buckets × 4 B = 2,944 B, allocated once and not budgeted |
| Depths 0 to 7 | Each gets its own set with a baseline (`BaselineDepths` = 8), created on first use |
| Unbudgeted key storage per state | `BaselineDepths` × `BaselineBytes` = 8 × 2,944 = 23,552 B, however deep the payload nests |
| Depth 8 and deeper | One shared set with no baseline (`CreateWithoutBaseline`), used as a stack: `PushFrame` at `{`, `PopFrame` at `}`. All of its storage is rented and budgeted, and it returns that storage when the outermost deep object closes. |
| Growth | Briefly charges old and new arrays together, so a set is refused at about two-thirds of the remaining budget |
| Per-depth bookkeeping | Sized by `Prepare(maxDepth)`, clamped to 4,096: a member counter, an overflow marker and a frame mark (about 21 B per depth), plus two tokeniser depth stacks at one bit per depth. Allocated only when it grows. |
| Lookup | Linear up to `LinearLimit` (8) keys, then hashed with `HashCode` (per-process random seed) and confirmed byte by byte |

## Stream-read quarantine (§5.6)

`StreamReadOperation` (`Ingest/StreamReadOperation.cs`) is the pooled `IValueTaskSource<RpcParseResult>` behind `RpcParser.ParseRequestAsync`.

1. The deadline fires and cancels the read, but the stream ignores cancellation and its read stays pending.
2. The operation completes at once with `PayloadTimeout`, or with the caller's cancellation if that came first.
3. It quarantines what the stream can still write into: the buffer stays rented and charged to the budget, and the state stays out of the pool.
4. Two holds release the quarantine: the caller's `GetResult` and the late read's completion. When both have let go, the buffer goes back cleared and the state returns to the pool.
5. If the read never completes, the state's finaliser returns the buffer once the stream is unreachable.

Cancelling the caller's token alone does not abandon a read: a stream that ignores it completes the call only at the deadline (a change to this is pending). Each timer and cancellation callback acts only on the read it was armed for, identified by `_readSequence`. Without that check, a late callback could hit the next read on a reused state (the ABA race).

## Allocation guarantees

§5.7 and G1 promise 0 B per operation in steady state. The `*AllocationTests.cs` files under `test/EccentricWare.Web3.RPC.Tests/` (in `Parser/`, `Walk/`, `Ingest/`, `Writing/`, `Diagnostics/`, `Buffers/` and others) assert 0 B for parsing (single call, batch of 100, malformed JSON), ingest, the writers and event delivery to a synchronous sink. Each measurement runs in a GC-free window and sums the per-thread allocation counts of every thread that runs measured work. Every measured round is asserted; there is no minimum-of-N. A process-wide cross-check (`GC.GetTotalAllocatedBytes(precise: true)`) catches allocations on other threads, with an allowance of 0. The guarantees are for Release builds (§5.7): the Debug CI job runs the same tests with the allocation-count assertions skipped (`EW_RPC_ALLOCATION_ASSERTS=off`).

| Precondition | Why |
| --- | --- |
| Warm-up done | The first parses on a state allocate its `RequestWalkScratch`, duplicate-key baselines, depth bookkeeping, `StreamReadOperation`, probe byte and timer. Warm-up must also reach the workload's peak demand, so every pool class and kept table array exists. |
| Live envelopes ≤ `EnvelopeStateCapacity` | Each excess envelope allocates one `EnvelopeState`. The default-capacity test asserts exactly one state per excess envelope, and nothing else. |
| Live buffers in each small size class ≤ that class's capacity | The default small pool keeps `max(C, min(4C, 4 MiB / length))` arrays per class, with C = `EnvelopeStateCapacity`, so it covers one buffer per live envelope. An envelope that holds several buffers of one class (a payload and an arena chunk of equal size, for example) needs more than C in that class. A supplied pool must itself be exact: `ArrayPool<byte>.Create` qualifies and `ArrayPool<byte>.Shared` does not (it keeps about 32 arrays per size per core and is not exact under contention). |
| Large buffers stay within `MaxRetainedBufferBytes` and `LargeBufferRetention` per class | Otherwise each rent allocates. |
| Spilled tables fit the table retention | A pooled state keeps spilled table arrays of at most 128 KiB, up to 32 MiB across the pool. Past that, tables come from `ArrayPool<T>.Shared`, which is not exact. |
| No cancelled or timed-out read in the cycle | A cancelled `CancellationTokenSource` cannot be reset, so the next read on that state allocates a new one (F35). |
| Consumer code allocates nothing | Sinks and (from P5) interceptors are outside the guarantee. |

**At concurrency 1,000, zero allocation needs `envelopeStateCapacity` above the concurrency.** The default small pool then keeps at least that many arrays in every class, so it needs no sizing of its own:

```csharp
using EccentricWare.Web3.RPC.Buffers;

int concurrency = 1000;
var pool = new RpcBufferPool(envelopeStateCapacity: concurrency + 24);
```

`ParserConcurrencyAllocationTests` still passes a purpose-sized `ArrayPool<byte>.Create(1 << 20, Math.Max(64, 4 * concurrency))` as `smallPool` in its 1,000-concurrency rows. The default small pool is asserted at `ProcessorCount` concurrency (`ParseRequestAsync_OnTheDefaultSmallPool_InParallel_AllocatesNothingAfterWarmUp`) and with a full state pool of live large payloads (`DefaultPoolAllocationTests`), not at 1,000.

## Rules for consumers

1. **Always dispose** every valid `RpcEnvelope` (use `using`) and every `PooledBufferWriter`. Disposing any copy of a handle invalidates all copies. The finaliser is a safety net that costs an allocation, not a lifetime strategy.
2. **Never use spans or `ref readonly` results after `Dispose`.** Copy what you need first: the indexer returns an `RpcMessage` copy, and `CopyTo` copies bytes into a writer (`GetPayload` returns a span, so it follows the same rule). There is no `Memory<byte>` accessor by design.
3. **Keep borrowed payloads unmodified** and alive until the envelope is disposed (`TryParseRequestBorrowed`). Otherwise the bytes you forward can differ from the bytes the library inspected (§5.6, contract rule 9).
4. **Pass writers by `ref`.** `RpcErrorWriter` and `RpcBatchWriter` are mutable `ref struct`s; a copy keeps its own state and frames the output twice.
5. **Keep an envelope on one logical path.** It may cross `await`; spans may not cross. Only `Dispose` is safe to call concurrently.
6. **Pass only ranges this envelope produced** to `Slice` and `CopyTo`.
7. **Await the `ValueTask` from `ParseRequestAsync` exactly once.**
8. **Advance everything you write** into a `PooledBufferWriter`; unadvanced bytes escape clearing.
9. **Dispose envelopes from ordinary code**, never from a finaliser or from work a finaliser starts (§15.3 rule 10). The library tolerates it at the cost of one state allocation; the envelope holds its buffers and budget until the collector runs.

## Spec and code differences

Draft 0.8 of the [specification](../design-spec.md) already describes the retention, clearing, budget, arena-limit and poisoning rules above. What remains are rows the specification marks Pending: decided, but not in the code at version 0.1.0.

| Topic | Spec | Code |
| --- | --- | --- |
| Payload storage (§5.2, §5.10) | Payloads above 64 KiB live in payload chunks, and `GetPayload` and `Slice` return segments | One pooled array per payload (or the caller's memory), and `GetPayload` and `Slice` return one `ReadOnlySpan<byte>` |
| Pool slot layout (§5.3.1) | Each slot and its link padded to 64 bytes in pools of up to 16,384 slots | Dense slot and link arrays; only the stripe heads are padded |
| First stream buffer (§5.6) | At most 16 KiB before the first data byte; `TrustDeclaredLengthUpTo` removed | A declared length up to `TrustDeclaredLengthUpTo` (64 KiB) is rented up front |
| Caller cancellation (§5.6) | Abandons a stuck read at once, as the deadline does | A stream that ignores the token completes the call only at the deadline |
| Writer clearing (§5.5.4) | `Reset` and `Dispose` clear every byte handed out | Only the advanced bytes, unless poisoning is on |
| Short array from a supplied small pool, then a throwing `Return` (§5.5.3, §5.5.6) | The budget is settled | The reservation stays charged and `TryRent` throws |
| Duplicate-key storage cap (§6.2, §6.3) | `MaxDuplicateKeyStorageBytes`, from P3 | Not in `RpcParserLimits`; the member limit and the budget bound the storage |
