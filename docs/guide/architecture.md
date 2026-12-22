# Architecture

EccentricWare.Web3.RPC is an allocation-free, fail-closed JSON-RPC 2.0 codec for EVM nodes (.NET 10, one assembly). Its first consumer is a JSON-RPC firewall and proxy. This guide describes version 0.1.0. Checked against the source at version 0.1.0. The [design specification](../design-spec.md) also covers later phases; anything not in 0.1.0 is marked **from Pn**.

The code is authoritative. Where it differs from the spec, the guide says so.

## Purpose and goals

The library parses payloads **in place**. Instead of building object graphs, it records `JsonRange` pointers (offset, length) into one pooled UTF-8 buffer, classifies each message and reports every outcome as a status (§1).

| # | Goal (§1.2) | State in 0.1.0 |
| --- | --- | --- |
| G1 | Zero managed allocations in steady state on the parse, classify, extract, write, intercept and event paths, as long as consumer code allocates nothing. | Met for request parsing, the error and batch writers and events, under the preconditions in [memory-and-lifetime.md](memory-and-lifetime.md#allocation-guarantees). |
| G2 | The parser tokenises request bytes once and re-reads only deferred `params`, lazy enumerators, nested typed data and response views. | Met: one walk, plus the deferred `params` reader. |
| G3 | Every outcome is an explicit status; ambiguity is rejected or flagged. | Met for the envelope level. |
| G4 | No parser differentials against the nodes in the dialect matrix for any message the library accepts and forwards. | Differential harness from P3. |
| G5 | No exception crosses the public API because of input, and input drives no internal exception path. | Met for every P1 read site. |
| G6 | No dependency on ASP.NET Core, `Microsoft.Extensions.*` or EF Core, direct or transitive. | Interim EF Core exclusion inside the repo (`Directory.Build.props`). CI and `scripts/publish.sh` both tolerate the known `DataTypes` 2.1.0 chain (`scripts/g6-known-violations.txt`; the maintainer waived the strict gate on 2026-12-22) and fail on any other forbidden dependency. A `DataTypes` release without EF Core removes the waiver (§4.4). |
| G7 | Trimming and Native AOT safe, with no reflection. | AOT smoke app in `test/EccentricWare.Web3.RPC.AotSmoke`; `DataTypes` 2.1.0 is not marked AOT-compatible (R9). |

## Component map

Namespaces follow the folders under `src/EccentricWare.Web3.RPC/`. `Core/` types live in the root namespace `EccentricWare.Web3.RPC`, and every other namespace uses them.

```mermaid
flowchart TD
  subgraph now["0.1.0: implemented"]
    Core["Core<br/>RpcEnvelope, RpcMessage, JsonRange,<br/>RpcOptions, statuses, flags"]
    Parsing["Parsing<br/>RpcParser, RpcRequestWalk, MessageWalk,<br/>JsonTokenizer, DuplicateKeySet"]
    Ingest["Ingest<br/>RpcPayloadReader,<br/>StreamReadOperation"]
    Buffers["Buffers<br/>EnvelopeState, RpcArena, RpcBufferPool,<br/>BoundedObjectPool, SmallBufferPool,<br/>PooledBufferWriter"]
    Writing["Writing<br/>RpcErrorWriter, RpcBatchWriter,<br/>RpcErrorMapping"]
    Diagnostics["Diagnostics<br/>RpcEventHub, IRpcEventSink, RpcEvent"]
  end
  subgraph stubs["Stubs and enums only"]
    Methods["Methods<br/>empty RpcMethodRegistry (full from P2)"]
    Fields["Fields<br/>RpcField, RpcFact layouts (filled from P3)"]
    Evm["Evm<br/>EvmLimits, status enums (P3-P5)"]
  end
  subgraph later["Enums only: later phases"]
    Proxy["Proxy (P5)"]
    Pipeline["Pipeline (P5-P6)"]
    Transport["Transport (P6-P7)"]
  end
  Parsing --> Ingest
  Parsing --> Buffers
  Parsing --> Writing
  Parsing --> Diagnostics
  Parsing --> Methods
  Parsing --> Evm
  Ingest --> Buffers
  Writing --> Buffers
  Core --> Buffers
  Diagnostics --> Methods
  Methods <--> Fields
  Proxy -.-> Core
  Pipeline -.-> Core
  Transport -.-> Core
```

The arrows show the main "uses" edges. The namespaces share one assembly and are not strictly layered. The full set of cross-namespace references, from `using` directives and qualified names:

| Namespace | References | Back-edges worth knowing |
| --- | --- | --- |
| Core | Buffers, Ingest, Parsing, Diagnostics, Writing, Methods, Fields | `RpcOptions` aggregates `RpcParserOptions`, `RpcIngestOptions`, `RpcBufferPool` and `RpcEventHub`; `RpcEnvelope.CopyTo` returns `RpcWriteStatus` |
| Buffers | Ingest, Parsing, Methods, Fields | `EnvelopeState` carries the pooled `StreamReadOperation` and `RequestWalkScratch` |
| Ingest | Buffers | `IRpcPayloadParseStep` hands the payload to the parser, which implements it. Ingest takes the payload and arena limits from `RpcOptions`, so it does not reference Parsing. |
| Parsing | Buffers, Ingest, Diagnostics, Methods, Writing, Evm | `RpcParseEvents` uses `RpcErrorMapping`; `RpcParserOptions.Evm` is `EvmLimits` |
| Writing | Buffers | `RpcErrorWriter` names `Parsing.RpcProfile` only in XML doc references |
| Diagnostics | Methods | Correlation, Transport and Evm appear only in XML doc references in `RpcStatusKind` |
| Methods, Fields | each other; Fields uses `EccentricWare.Web3.DataTypes` | |

The spec's target component diagram (§4.1) adds `RpcPipeline`, the forward builder, merger, canonicaliser, redactor, `EvmFacts`, `EvmResultReader` and the HTTP and WebSocket transports. None of them exists in 0.1.0.

## Phase roadmap

The Version column is the specification's own phase numbering (§21). The first published release, 0.1.0, contains the P1 scope; the later phases are not yet built. Each phase depends only on earlier phases (§21).

| Phase | Version | Deliverable (§21) | In the tree at 0.1.0 |
| --- | --- | --- | --- |
| P0 | 0.0.1 | Scaffolding: props, analyzers, PublicAPI, pack and publish scripts, CI, smoke apps, benchmark baselines | Done: `scripts/`, `.github/workflows/`, `test/*Smoke`, `EccentricWare.Web3.RPC.Benchmarks/` |
| P1 | 0.1.0 | Buffers, arena, handles, pools and budget, ingest, unescaper, key matcher, envelope walk, limits, invariants, profiles, dialects, status precedence, batch rules, error mapping, error and batch writers, event hub, R1 and the tokeniser | Done, including the fail-closed API; `GetDescriptor` is deferred to P2, and `RpcChannelEventSink`, `RpcEventRecord` and `/samples/` to P6 and P8 |
| P2 | 0.2.0 | Registry, prefix rules, Appendix A, classification, `RpcMethodDescriptor`, `GetDescriptor` | Stub: `RpcMethodRegistryBuilder.Build()` returns an empty registry, so every message is `Unlisted` with `OpaqueParams` |
| P3 | 0.3.0 | EVM extraction, grammar, facts, raw transactions, signing hash, differential harness | Layouts only: `RpcField` (16 B), `RpcFact` (48 B), `EvmLimits`. Nothing fills the field or fact tables yet |
| P4 | 0.4.0 | EIP-712 parse, views, digest, recognisers | Enums in `Evm/TypedData/` |
| P5 | 0.5.0 | Response parsing, correlation, result views, request writer, dispositions, forward builder, merger, canonicaliser, redactor, interceptors | Enums in `Proxy/`, `Pipeline/`, `Correlation/`, `Evm/Results/` |
| P6 | 0.6.0 | HTTP transport, middleware, telemetry, `RpcChannelEventSink` | `RpcTransportStatus` only |
| P7 | 0.7.0 | WebSocket client, server, subscriptions, relay maps | `RpcBackpressurePolicy` only |
| P8 | 1.0.0-rc | Full differential matrix, fuzzing campaign, `EventSource`, README, `/samples/` | Not started |

`Solana/SolanaFieldIds` reserves the Solana protocol code (§9.13); it holds no method table.

## Design principles

| Principle | How the code does it | Spec |
| --- | --- | --- |
| **In-place parsing** | Each message stores `JsonRange` values (8 bytes, `int Offset`, `int Length`) into one unified address space: payload bytes first, then arena bytes. `RpcEnvelope.Slice` resolves a range through the envelope, which bounds-checks it and checks the generation. A range holds no reference, so it stays safe to copy after disposal. | §1, §5.1, §5.2 |
| **Tokenise once** | `RpcRequestWalk` makes one pass with `JsonTokenizer`, feeds each message to `MessageWalk`, and walks every value token by token (no `Skip`), so every container gets the depth and duplicate checks. When `params` precedes `method`, a second reader re-reads only the `params` range and sets `RpcMessageFlags.DeferredExtraction`. | G2, §6.1 |
| **Fail closed** | Every result is a status (`RpcParseStatus`, `RpcMessageStatus`, `RpcWriteStatus`). A failed message is stored cleared: no method, no params, `Unlisted`, `OpaqueParams`. `RpcParseResult.AllMessagesSucceeded` is the precondition for raw forwarding; `IsPayloadSuccess` alone is not a forwarding gate (see the [consumer contract summary](proxy-guide.md#consumer-contract-summary)). `EnvelopeState.AddMessage` throws on a `default` message, because one would read as a success. The arena limit counts reserved chunk capacity, so it trips early, never late. | G3, §5.4, §15.3 |
| **No exceptions on input** | `JsonTokenizer` and `JsonUnescaper` report errors as values. `RpcPayloadReader` maps stream faults to `PayloadAborted` or `PayloadTimeout`. Only caller errors throw, for example a null stream, a negative declared length, an `Unknown` protocol, cancellation of the caller's own token, an out-of-range index or range, and use of a disposed envelope. | G5, §5.6 |
| **Zero allocation in steady state** | Pooled `EnvelopeState` objects with inline tables, a budgeted `RpcBufferPool`, `StreamReadOperation` as a reusable `IValueTaskSource<RpcParseResult>`, `RpcEvent` as a `ref struct`, and `ref struct` writers. | G1, §5.7 |

## R1: the custom tokeniser

**Decision** (2026-11-25): option B. A custom non-throwing tokeniser replaced `Utf8JsonReader` at every read site. The figures below come from the R1 spike.

**The problem.** `Utf8JsonReader` rejects malformed JSON by throwing `JsonException`. Each rejection therefore costs an exception, and the §18 gate allows 12 µs per rejection.

| Measure (R1 spike) | A: `Utf8JsonReader` + `catch` | B: custom tokeniser |
| --- | --- | --- |
| Rejection, mean (11 small malformed cases) | 7.1-10.0 µs | 0.08-0.45 µs |
| Rejection, p99 | 15.1-25.2 µs (over the gate) | 0.2-0.9 µs |
| Allocation per rejection | 1,192-1,496 B | 0 B |
| Rejection with a stack-trace `FirstChanceException` handler | +24-73% time, +122-158% bytes | handler never runs |
| Malformed flood, 12 threads, scaling over 1 thread | 2.87× (75 Gen0 per 2 s) | 6.15× (no GCs) |
| Valid `eth_call` throughput at 12 threads, 0% → 10% malformed | 12.2 M → 2.54 M ops/s | 14.6 M → 13.2 M ops/s |
| Valid path, B/A time ratio (BenchmarkDotNet run 2) | 1.00 | 0.73-0.96 (parity within noise at 128 KiB and 4 MiB) |
| Differential check on 300,198 inputs (6,421,449 tokens) | reference | 0 mismatches |

Caveat: about six foreign CPU-bound processes ran during the measurements, so absolute numbers are inflated. The comparisons pair both options within one run.

**What shipped** (`src/EccentricWare.Web3.RPC/Parsing/JsonTokenizer.cs`):
- An internal `ref struct` over one contiguous buffer. It validates every byte it passes against RFC 8259, never throws, never allocates, and reports the exact offending byte.
- It does not validate UTF-8; `RpcRequestWalk` runs `Utf8.IsValid` first (I1).
- Token, depth and offset semantics match `Utf8JsonReader` with default options, so tests can compare the two token by token.
- Depths 0 to 63 use one inline `ulong`. Deeper limits, up to `MaxDepthCeiling` (4,096), take caller scratch (`DepthScratchLength`; 504 bytes at 4,096). `RequestWalkScratch` holds separate stacks for the main and deferred readers.
- Pass readers by `ref`. A copy forks the position but shares the deep scratch, which corrupts both readers.
- The R1 spike code (`Benchmarks/R1/`) is no longer in the tree. `bench/EccentricWare.Web3.RPC.Benchmarks/Tokeniser/` benchmarks the production tokeniser.

Open item, from P5: §10.5 streaming response validation needs incremental input, which the tokeniser does not support.

## Threading model (§4.5)

| Kind | Types in 0.1.0 | Rule |
| --- | --- | --- |
| Shareable | `RpcParser`, `RpcOptions`, `RpcMethodRegistry`, `RpcEventHub`, `RpcBufferPool` | Immutable or internally synchronised. Build once, share everywhere. |
| Shareable, from later phases | `RpcPipeline` (from P5), transports (from P6) | Same rule. |
| One owner | `RpcEnvelope`, including its read members | One logical request path at a time. The envelope may cross `await`; spans taken from it may not. Only `Dispose` is safe to call concurrently. |
| One owner | `PooledBufferWriter`, `RpcErrorWriter`, `RpcBatchWriter` | One writer per output. Only `PooledBufferWriter.Dispose` is safe to call concurrently. |
| Consumer code | `IRpcEventSink`; interceptors from P5 | Shared singletons: implementations MUST be thread-safe. |

The spec's shareable list (§4.5) includes `RpcBufferPool`. Every member is thread-safe, and one pool is meant to be shared across parsers, writers and transports: one per process or listener, never one per connection or request (§5.5.5).

## Spec and code differences

| Topic | Spec | Code |
| --- | --- | --- |
| Namespace layering (§4.2) | Two accepted back-edges: Buffers to Parsing and Ingest, Core to Parsing and Writing | Matches for those two. Core also references Buffers, Ingest, Diagnostics, Methods and Fields (see the reference table above), which §4.2 does not list as exceptions. |
| Tokeniser coverage (G5, §6.1) | "every read site", including typed data and response views | Typed data arrives from P4 and response views from P5. The `JsonTokenizer` doc comment uses the present tense for them. |
