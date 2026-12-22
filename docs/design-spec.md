# EccentricWare.Web3.RPC: design specification

| | |
| --- | --- |
| Document status | Draft 0.8, for review. P0 and P1 are delivered. Text marked **Pending** is normative but not yet implemented; §0 says how to read it, and §21 gives the order of the pending work. |
| Date | 2026-12-08 |
| Package | `EccentricWare.Web3.RPC`, version 0.1.0 (the first publish, §16.5), published to nuget.org on 2026-12-22 (tag `v0.1.0`). The version policy is §16.5. |
| Target | .NET 10 / C# 14, `net10.0` only, one assembly |
| Dependencies | `EccentricWare.Web3.DataTypes`, in a release without EF Core (§4.4). No ASP.NET Core, no `Microsoft.Extensions.*`, no EF Core. |
| Author / company | EccentricBlock / EccentricWare |
| Repository | https://github.com/EccentricBlock/EccentricWare.Web3.RPC |
| Licence | GPL-3.0 (repository `LICENSE`, shipped in the package; §16.3, R8) |

## 0. Conventions

- **MUST**, **MUST NOT**, **SHOULD**, **SHOULD NOT** and **MAY** are used as in RFC 2119. Each MUST names something a test can observe: a status, a value, an exception, a count or an allocation.
- Claims about external software carry a tag:
  - **[V: source]** means the claim was checked against that source while writing this draft;
  - **[U]** means unverified. Every [U] claim is marked where it appears, and no code may depend on one until the differential job (§17.4) or a named source resolves it.
- Notation:
  - `ROS<T>` means `ReadOnlySpan<T>`;
  - sizes are in bytes, and KiB and MiB are binary (4 MiB = 4,194,304);
  - "node" means an upstream JSON-RPC server (geth, Nethermind, reth, Erigon, Besu, or a hosted provider);
  - C is `RpcBufferPool.EnvelopeStateCapacity` (§5.3) everywhere. The payload-chunk geometry of §5.10 uses S (payload-chunk array), G (guard) and O = S − G (owned bytes, the stride).
- **The enumerations in Appendix F are normative.** If any text in the body disagrees with them, Appendix F wins and the text is a defect.
- **Authority.** This specification governs the library. A rule stated only in a code comment, a guide or the package README is not normative until the specification carries it.
- **Pending text.** A paragraph, row or bullet marked **Pending** states a decided requirement whose code has not landed. Until that code lands, the code conforms to the text marked **Today** beside it, or, where there is none, to the rest of the section; the pending text is the acceptance criterion for the change that lands it. **Each change that lands pending code MUST, in the same change, remove every Pending marker and the "Today" text it supersedes, wherever they appear in this specification, and update the header status line**, so the specification matches the code after every landing, even if later work stops. The last change of a body of pending work MUST verify that no Pending marker for it remains.
- **Phases.** "From Pn" means the rule applies from phase Pn (§21). A rule with no phase applies from P1.

## 1. Purpose and scope

The library is a JSON-RPC 2.0 codec and transport for Web3 nodes, built for minimal CPU and memory use and for safe handling of untrusted input. It parses requests and responses **in place**: instead of deserialising into object graphs, it records `JsonRange` pointers (offset and length) into one pooled UTF-8 payload: one span, or, once §5.10 lands, payload chunks in one logical address space (§5.10). On top of that it:

- classifies every call;
- extracts the protocol fields that policy code needs and decodes them into `DataTypes` values on demand;
- records a per-message **disposition** (forward, reject, answer locally);
- provides writers, an **interception pipeline**, a structured **event stream**, and HTTP and WebSocket transports.

The library is new and stands alone. An older code base was reviewed for ideas and defects (§3.2), and nothing in this library references it.

### 1.1 Decisions taken

| Topic | Decision |
| --- | --- |
| Scope | Codec, interception pipeline, events, writers and transports. There is no typed per-method client API in v1. |
| Protocols | EVM in full. The core is protocol-neutral, so Solana can be added without breaking changes (§9.13). |
| Strictness | Profiles sit on top of invariants that cannot be relaxed. Ambiguous constructs are rejected unless canonical forwarding or a pinned dialect neutralises them (§6.4 to §6.6). The default profile is `Strict`. |
| Responses | Full inspection: validation, correlation and typed lazy views (§10). |
| Hooks | Request, response and notification interceptors, plus transport middleware (§12). |
| Events | Structured, allocation-free events delivered to consumer sinks and to an `EventSource`, alongside metrics and traces (§13). |
| EF Core | No dependency, not even a transitive one. This needs a `DataTypes` release without EF Core (§4.4). There is no `JsonConverters/` folder in v1. |
| Sender recovery | Interface only (`IEvmSignatureRecovery`). The library has no secp256k1 dependency. |
| Payload limit | 4 MiB for requests by default. |
| Error codes | No codes reserved for consumer denials. |
| WebSocket | In scope for v1, as both client and server (§14.3). |
| EIP-712 | The inner document is parsed in v1 (§9.11). |
| Batch order | Merged responses keep request order. |
| Packaging | Pack and publish scripts are written in P0. Nothing is published (§16). |
| Licence | GPL-3.0. |
| Dialects | Track the latest stable release of each node (§6.6). |
| Canonical forwarding | The default for `Compatible` and `Permissive`. `Strict` defaults to raw bytes (§11.4). |

### 1.2 Goals

| # | Goal | Measured by |
| --- | --- | --- |
| G1 | Zero managed allocations in steady state (defined in §5.7) on the parse, classify, extract, write, intercept and event paths when no consumer code allocates | Allocation tests (§17.2) |
| G2 | Request bytes are tokenised once. Re-reads happen only for: deferred `params` extraction (§6.1), lazy enumerators over already-validated ranges, nested typed-data documents, and response views. | Design review; benchmarks |
| G3 | Fail closed: every outcome is an explicit status, and ambiguity is rejected or flagged | Profile matrix tests |
| G4 | No parser differentials against the nodes in the dialect matrix, for every message the library accepts and forwards | Differential job (§17.4) |
| G5 | No exception crosses the public API because of input. Input drives no internal exception path either: the library's own non-throwing tokeniser reports malformed JSON as a status at every read site (the envelope walk, deferred `params`, nested typed data and response views; §6.1). Consumer interceptor exceptions are contained (§12.6). Faults in consumer-supplied components (a supplied pool, `TimeProvider` or stream throwing an exception §5.6 does not map, an event sink, an interceptor) are not input and are outside G5; §5.5.6 states what each does. | Fuzzing (§17.5) |
| G6 | No dependency on ASP.NET Core, `Microsoft.Extensions.*` or EF Core, direct or transitive | CI check of the packed `.nuspec` and a consumer `deps.json` (§4.4) |
| G7 | Trimming and Native AOT safe, with no reflection | `IsAotCompatible` analyzers plus an AOT smoke app. `DataTypes` 2.1.0 declares `IsAotCompatible=False` and `IsTrimmable=False` (R9). |

### 1.3 Non-goals (v1)

- A typed per-method client API.
- Endpoint selection, load balancing, health scoring, retries across endpoints, rate limiting, caching and policy decisions. The library supplies facts, dispositions, middleware and events; consumers implement these features with them.
- Solana method tables and extraction (the extension points are specified).
- Signing, key management, secp256k1 and KZG verification.
- HTTP/3, IPC and server-side HTTP hosting (consumers bring Kestrel or another host).
- Rewriting request **params** through interceptors. Consumers that need different params compose a new request with the writers (§11.1).

### 1.4 Usage scenarios

1. **Inspecting proxy:**
   1. parse the client payload;
   2. set a disposition per message using its classification and facts;
   3. forward the `Forward` messages upstream as one batch with rewritten ids;
   4. correlate the response;
   5. run the response interceptors;
   6. merge everything in request order.
2. **Client:** compose requests with `RpcRequestWriter`, send them over HTTP or WebSocket, and read typed views.
3. **Subscription relay:** accept client WebSocket connections, map client subscriptions to upstream subscriptions, intercept and relay `eth_subscription` notifications with backpressure.

```mermaid
sequenceDiagram
  autonumber
  participant C as Client
  participant P as Consumer
  participant L as Library
  participant N as Node
  C->>P: payload
  P->>L: RpcParser.TryParseRequest
  L-->>P: RpcEnvelope (+ events)
  P->>L: env.SetForward / env.Reject / env.RespondLocally per message
  L->>L: request interceptors (may reject or answer locally)
  P->>L: RpcForwardBuilder.Build → upstream payload + RpcForwardPlan
  P->>L: transport.SendAsync (through middleware)
  L->>N: POST / WS send
  N-->>L: response payload
  L->>L: parse, correlate (plan), response interceptors (may replace results)
  P->>L: RpcBatchMerger.Write (dispositions + upstream + actions, request order, client ids)
  P-->>C: response payload
```

## 2. Terminology

| Term | Meaning |
| --- | --- |
| Payload | The bytes of one HTTP body or one complete WebSocket message: one message or one batch. |
| Envelope | `RpcEnvelope`, a 16-byte handle to the pooled state of one parsed payload (§5.3). |
| Message | `RpcMessage`, one JSON-RPC object in an envelope (Appendix F, `RpcMessageKind`). |
| Arena | Non-moving pooled storage owned by an envelope, used for decoded and unescaped data (§5.2). |
| Range | `JsonRange(Offset, Length)`, an address in the envelope's unified address space (§5.2). |
| Field | An extracted protocol value (for example `CallTo`), stored as an `RpcField`. |
| Fact | A decoded, cached typed value of a field. |
| Disposition | The consumer's (or an interceptor's) decision for a request message: `Undecided`, `Forward`, `Reject`, `RespondLocally` or `Drop` (§11.3). |
| Response action | An interceptor's decision for a response message: `Continue`, `ReplaceResult`, `ReplaceError` or `Drop` (§12.3). |
| Exchange | One client payload together with everything derived from it (forward plans, upstream responses, events), identified by `ExchangeId` (§13.2). |
| Profile | A preset of tolerance options (§6.5). |
| Dialect | A pinned upstream implementation whose interpretation of ambiguous constructs is known (§6.6). |
| Invariant | A rule that every profile and dialect enforces (§6.4). |
| Folds to | Equal under Go `encoding/json` key matching: ASCII case-insensitive, plus U+017F `ſ` ≡ `s` and U+212A `K` ≡ `k`. **These two are the only non-ASCII code points that fold to ASCII letters** (F9). |
| Buffer pool | `RpcBufferPool` (§5.5). It owns four stores: the **state pool** (pooled `EnvelopeState` objects, §5.3); the **small pool** (byte arrays of 16 B to 1 MiB); the **large pool** (byte arrays of 2 MiB to 1 GiB); and the **table budget** (side-table arrays a pooled state keeps, §5.4). "The shared array pool" means only `ArrayPool<T>.Shared`. |
| Exact pool | A pool whose rent misses only when it was empty at one instant, and whose return drops only when every slot was taken (§5.3). |
| Limit | A parser or ingest bound on one payload (§6.2, §5.6). Exceeding it gives a status. |
| Budget | `MaxOutstandingBytes`: the live rented bytes of one buffer pool, across all its envelopes and writers (§5.5). A refusal gives a status. |
| Budget scope | From P5: an `RpcBudgetScope`, a sub-budget charged alongside the pool's, normally one per tenant (§5.5.3). |
| Exchange maximum (E) | From P5: the most memory one proxy exchange can hold at the options in use: request parse, outbound body, one upstream response and merged output (§5.8). |
| Capacity | The number of objects a pool keeps: C for states (§5.3), the class capacity for byte arrays (§5.5). |
| Retention | Memory a pool keeps after return. It follows the historical peak and never trims (§5.8). |
| Steady state | The preconditions under which the zero-allocation rows of §5.7 hold (defined there). |
| Lease | The per-rent release token of an `EnvelopeState`: one release per rent (§5.3). |
| Arena chunk | A pooled array holding arena bytes (§5.2). |
| Payload chunk | **Pending.** A 65,536-byte pooled array holding O = 63,488 owned payload bytes and a 2,048-byte guard (§5.10). |
| Guard | **Pending.** The last G bytes of a payload chunk: a library-made copy of the first G bytes of the next payload chunk (§5.10). |
| Writer segment | **Pending.** One array of a segmented `PooledBufferWriter` (§5.10.8). It has no guard. |
| Exposed id | An id whose own token was valid (§7.1). |

"Chunk" alone is not used: every use says arena chunk, payload chunk or writer segment. The one exception is §5.10, where "chunk k" abbreviates "payload chunk k".

## 3. Findings that shape the design

### 3.1 Verified behaviour

| # | Behaviour | Consequence | Tag |
| --- | --- | --- | --- |
| F1 | `Utf8JsonReader` does not validate UTF-8 inside strings (`0xFF` and overlong sequences are accepted). | A `Utf8.IsValid` pass is mandatory. It takes about 0.1 ms for 4 MiB of ASCII. | [V: probe] |
| F2 | `Utf8JsonReader` throws on a leading UTF-8 BOM. | Strip or reject the BOM before reading. | [V: probe] |
| F3 | Non-whitespace after the root value throws. | The parser stops when the root closes and scans the remaining bytes itself (`TrailingContent`). | [V: probe] |
| F4 | A lone surrogate escape passes `Read()`, but `CopyString` throws `InvalidOperationException`. A short destination throws `ArgumentException`. | Use a custom non-throwing unescaper (§6.3). | [V: probe] |
| F5 | `ValueTextEquals` compares unescaped text. `ValueIsEscaped` is reliable. | Use it on the escaped path. | [V: probe] |
| F6 | Nesting deeper than 64 allocates inside the reader (32 B at depth 70, 648 B at depth 2,100). | Request depth ≤ 64. Superseded by R1: the library's tokeniser replaces the reader, and its depth stack never allocates (§6.1). | [V: probe] |
| F7 | Malformed JSON costs about 9 µs, against 0.19 µs to parse a valid 80-byte payload. | About 50× amplification. Resolved by R1: the library's tokeniser rejects without throwing. | [V: probe, indicative] |
| F8 | `Array.Clear` of 4 MiB takes about 0.12 ms. | Clearing used regions is affordable. | [V: probe] |
| F9 | Go `encoding/json` matches struct keys case-insensitively. **An exhaustive scan of every code point found exactly two non-ASCII runes that fold to ASCII: U+017F → `s` and U+212A → `k`.** Duplicates resolve last-wins, including case-variant duplicates. Invalid UTF-8 and lone surrogates silently become U+FFFD. `null` means absent. | Folding is a bounded byte check. Duplicates are fatal. | [V: Go 1.26 probe, scan of U+0080 to U+10FFFF] |
| F10 | geth 1.17 parses the **envelope** with its own routine: exact keys after unescaping, and last-wins, except that a later `null` or non-string duplicate of `method` or `jsonrpc` leaves the earlier value in place (so `{"method":"eth_sendRawTransaction","method":null}` executes `eth_sendRawTransaction`); unknown members ignored, `jsonrpc` must equal `"2.0"`, `params: null` treated as absent, `null` batch items invalid. Params are still decoded with `encoding/json` (F9). geth ≤ 1.16 probably decoded the envelope with `encoding/json` too [U]. | Envelope fold variants are an invariant violation (I6). | [V: geth v1.17.10 rpc/json.go] |
| F11 | geth params are positional only. Extra arguments are rejected, and `null` or missing required arguments are rejected. | EVM extraction is positional. | [V: geth v1.17.10 rpc/json.go] |
| F12 | geth `hexutil` accepts `0x` and `0X`. Quantities reject leading zeros. `Uint64` allows at most 16 digits. | Grammars QUANTITY64 and QUANTITY256. `0X` only by profile. | [V: geth v1.17.10 common/hexutil] |
| F13 | geth `BlockNumberOrHash` accepts: tags; hex ≤ 2⁶³−1; a bare 66-character hash; or an object with exactly one of `blockNumber` and `blockHash`, plus `requireCanonical`. `BlockNumber` strips quotes **without unescaping**, also accepts tags, and is used for `blockNumber` inside the object. | Grammars `BLOCK_TAG` and `BLOCK_ID` (§9.6). | [V: geth v1.17.10 rpc/types.go] |
| F14 | geth `TransactionArgs` keys are listed in Appendix B. `type` is not one of them, so geth ignores it. Unequal `data` and `input` is an error only on the send, sign and fill paths (`setDefaults`); for `eth_call`, `eth_estimateGas`, `eth_createAccessList`, `debug_traceCall` and simulate, `input` silently wins. | Call-object key table. I11 is stricter than geth everywhere, and `CallEffectiveInput` prefers `input`. | [V: geth v1.17.10 internal/ethapi/transaction_args.go] |
| F15 | geth limits: 5 MiB HTTP body, 1,000 batch items, 25 MB batch response. | Library defaults are stricter. | [V: geth v1.17.10 rpc/http.go, node/defaults.go] |
| F16 | `DataTypes` `EvmTransactionForm` is `SignedTransaction` or `SigningPayload`; there is no blob network form. `RLPDecodeLimits.Default.MaxEncodedBytes` is 1 MiB. `EvmTransactionView` exposes `Type`, `ChainId`, `Nonce`, `To`, `Value`, `Data` and `AuthorizationCount`, but **not** gas, fee or access-list fields. | The library unwraps blob wrappers itself and computes signing hashes from RLP children, not from view fields (§9.10). | [V: probe; DataTypes documentation] |
| F17 | `DataTypes` parsers are lenient: `uint256` accepts decimal, `"0x"` and `"0x01"`; `Address` accepts unprefixed hex and Base58. `Address` is 40 bytes and unmanaged; `HexBytes` holds a reference. | `EvmGrammar` gates every decode. | [V: probe] |
| F18 | geth has removed `personal_*`, `eth_coinbase`, `eth_mining`, `eth_hashrate`, `eth_getWork` and `eth_submitWork`. It provides `eth_sendRawTransactionSync`, `eth_config`, `eth_getStorageValues`, `eth_fillTransaction`, `eth_resend`, `eth_simulateV1`, `eth_baseFee` and the `transactionReceipts` subscription. | Appendix A. | [V: geth v1.17.10] |
| F19 | geth batch failure shapes:<br>• empty batch: a non-array -32600;<br>• too many items: a one-element array holding -32600 `batch too large`, with the first call's id;<br>• response too large: the remaining calls get -32003;<br>• batch timeout: the remaining calls get -32002. | The correlator recognises these (§10.3). | [V: geth v1.17.10 rpc/handler.go, rpc/errors.go] |
| F20 | geth `decodeStorageKey` accepts an optional `0x`/`0X`, odd lengths (left-padded) and at most 64 digits. | `STORAGE_SLOT` grammar. | [V: geth v1.17.10 internal/ethapi/api.go] |
| F21 | `ArrayPool<byte>.Shared` reuses 4 MiB and 32 MiB arrays and trims only under memory pressure. `MaxResponseDrainSize` defaults to 1 MiB. `ClientWebSocketOptions.KeepAliveTimeout` exists. `HttpRequestError` classifies failures. | The library does not use `Shared` for byte buffers: its own large pool bounds retention per power-of-two class (§5.5.2). §14.2, §14.3. | [V: probe, .NET 10.0.115] |
| F22 | geth blob sidecar in `TransactionArgs`: `blobs` may come alone (geth computes commitments and proofs). `commitments` and `proofs` must come together. Proof count must be either the blob count (legacy) or the blob count × 128 (cell proofs). | Sidecar rules (§9.5). | [V: geth v1.17.10 internal/ethapi/transaction_args.go] |
| F23 | geth `BlockOverrides` has **no JSON tags**, so its keys are Go field names matched case-insensitively: `number`, `difficulty`, `time`, `gasLimit`, `feeRecipient`, `prevRandao`, `baseFeePerGas`, `blobBaseFee`, `beaconRoot`, `withdrawals`. `eth_simulateV1` rejects unknown block and account override keys; elsewhere unknown keys are ignored. | Appendix B; deep validation. | [V: geth v1.17.10 internal/ethapi/override/override.go, simulate.go] |
| F24 | geth `StateOverride` is `map[common.Address]OverrideAccount`, and `state`/`stateDiff` are `map[common.Hash]common.Hash`. Keys that decode to the same value collapse, last-wins. | Duplicates are detected by decoded value (§9.4). | [V: geth v1.17.10 override.go] |
| F25 | geth `HexOrDecimal64` accepts a quoted or bare token, hex (`0x`) or decimal; quotes are stripped without unescaping. | `QUANTITY_OR_DECIMAL`. | [V: geth v1.17.10 common/math/integer.go] |
| F26 | geth EIP-7702 authorisation JSON keys are `chainId`, `address`, `nonce`, `yParity`, `r` and `s`, all required. | Appendix B. | [V: geth v1.17.10 core/types/gen_authorization.go] |
| F27 | geth filter and subscription ids are 128-bit random values encoded as quantities, generated by a non-cryptographic PRNG seeded once from a cryptographic source. Filters allow at most 4 topic positions and 1,000 alternatives per position; there is no address cap; `blockHash` with a block range is an error. | Ids are opaque, bounded strings. The relay issues its own unguessable ids (§14.3). Filter caps are in §9.5. | [V: geth v1.17.10 rpc/subscription.go, eth/filters/api.go] |
| F28 | **The managed `WebSocket` validates UTF-8 in text frames itself.** On invalid UTF-8 it sends close 1007, throws `WebSocketException` and leaves the socket `Aborted`. `KeepAliveTimeout` exists only on `ClientWebSocketOptions` and `WebSocketCreationOptions`, and the abstract `WebSocket` has no ping API. | The reader loop maps `WebSocketException`. Keep-alive applies only to sockets the library creates (§14.3). | [V: probe] |
| F29 | **Calling `HttpMessageInvoker.SendAsync(request, ct)` on an `HttpClient` buffers the whole response body** (it uses `ResponseContentRead`, up to `MaxResponseContentBufferSize`, 2 GiB by default). Body-read failures surface as `HttpIOException` (carrying `HttpRequestError`), `IOException` or `OperationCanceledException`. `HttpRequestMessage` is single-use. `HttpClient.SendAsync` allocates a linked CTS per request. | §14.2 never sends through the base overload of a supplied `HttpClient`. | [V: probe] |
| F30 | `ArrayPool<byte>.Shared.Rent(4 MiB + 1)` returns 8 MiB, and `Rent(32 MiB + 1)` returns 64 MiB. | The library's pools round to power-of-two classes in the same way, so buffers are capped at the limit, never limit + 1 (§5.6); once §5.10 lands, payloads above 64 KiB rent no array above 64 KiB. | [V: probe] |
| F31 | `Utf8JsonReader.Skip()`/`TrySkip()` read nested tokens internally, so the library's depth checks never see them, and an over-deep subtree throws. A reader over a sub-range starts at `TokenStartIndex = 0` and `CurrentDepth = 0`. The root `StartObject` has `CurrentDepth = 0`. | No `Skip`. Sub-range readers rebase offsets and depth (§6.1). | [V: probe] |
| F32 | geth treats **any method ending in `_subscribe`** as a subscription request, dispatched by `(namespace, first param)`; the first param is unescaped. Any method ending in `_unsubscribe`, in any namespace, reaches the connection's unsubscribe handler. So `debug_traceChain` runs as `debug_subscribe ["traceChain", …]`, and `admin_peerEvents` as `admin_subscribe ["peerEvents"]`. | Suffix rules and subscription-kind descriptors (§8.2). | [V: geth v1.17.10 rpc/json.go, rpc/handler.go] |
| F33 | geth `TraceConfig` has no JSON tags (keys `tracer`, `timeout`, `tracerConfig`, plus embedded `enableMemory`, `disableStack`, `disableStorage`, `enableReturnData`, `limit`, `overrides`). `TraceCallConfig` adds `stateOverrides`, `blockOverrides` and `txIndex`. `tracer` may be JavaScript, run in the node. State overrides with both `state` and `stateDiff` are rejected. Simulate caps: 256 blocks, 5,000 calls per block, 10,000 calls in total. | Trace configs are validated objects (§9.5). | [V: geth v1.17.10 eth/tracers/api.go, eth/tracers/logger, override.go, simulate.go] |
| F34 | **.NET 10 `System.Net.Http` telemetry** (the activity's `url.full` tag and the `RequestStart` EventSource event) redacts query strings but **not path segments**. | Endpoint keys belong in headers (§14.2). | [V: probe] |
| F35 | With a `MeterListener` attached, `Counter.Add` with an enum-valued tag allocates 24 B (boxing); pre-boxed tags allocate nothing. `PoolingAsyncValueTaskMethodBuilder` allocates about 120 B per call above roughly `ProcessorCount` concurrent awaits. `CancellationTokenSource.TryReset()` returns `false` after `Cancel()`. | Pre-boxed tags (§13.6). Hand-written `IValueTaskSource` (§5.7). Cancelled CTSs are replaced, never reused, in ingest (§5.6) and transports (§14.2, §14.3). | [V: probe] |
| F36 | geth filters treat `address: []`, an empty inner topic array, and `null` inside an inner topic array as **wildcards**. Addresses and per-position topics are capped at 1,000 (`LogQueryLimit`). | These forms are rejected, so "empty" can never be misread as "none" (§9.5). | [V: geth v1.17.10 eth/filters/api.go, eth/ethconfig] |
| F37 | EIP-7594 network wrapper: `[tx_payload_body, wrapper_version = 1, blobs, commitments, cell_proofs]`, with `cell_proofs` = 128 × blobs; geth tells v0 from v1 by whether the second element is a list. At most 6 blobs per transaction. | §9.9. | [V: EIP-7594 and geth core/types/tx_blob.go] |
| F38 | `Address.TryParse` (UTF-8) takes about 193 ns and `uint256.TryParse` about 217 ns, much slower than a direct hex decode of already-validated text. `DataTypes` `Keccak256` is one-shot only (`ComputeHash(ROS<byte>, Span<byte>)`). | Facts decode validated text directly (§9.7). Typed-data hashing buffers in pooled scratch charged to the budget (§9.11). | [V: probe] |
| F39 | `System.Threading.Lock` allocates its wait event (280 B on .NET 10 CoreCLR) on the first contended wait. A contended `Monitor` allocates nothing managed on CoreCLR, and 184 B once per object on Native AOT, where it is built on `Lock` (120 B). The runtime's timer-queue locks allocate 280 B each on their first contended wait, once per process. | The ingest gate is a `Monitor`. The timer-queue allocations are outside the guarantee; tests pre-warm them (§5.7, §17.2). | [V: R-I probes, AOT smoke, .NET 10.0.15] |
| F40 | A short weak reference (`trackResurrection: false`) is cleared by the collection that finds its target unreachable, before the target's finaliser is queued, and a resurrecting finaliser does not restore it. `GC.SuppressFinalize` on an object whose finaliser is already queued stops that finaliser from running. | The resurrection rule (§5.3.3). Re-verified on each runtime major. | [V: `EnvelopeLeaseTests`, AOT smoke, .NET 10.0.15, workstation and server GC] |
| F41 | geth answers each **non-batch** message in its own goroutine (`handleMsg` → `startCallProc`), so responses on one WebSocket connection arrive in no fixed order. | An upstream WebSocket relay sends forwarded notifications as calls, never attributes errors by order (§14.3). | [V: geth v1.17.10 rpc/handler.go:298-305, :438-446] |
| F42 | geth caps: `eth_getStorageValues` at 1,024 slots in total (`maxGetStorageSlots`); filters expire after 5 minutes without polling; the WebSocket read limit is 32 MiB; an oversized response is -32003 and a client limit is -38026. | `MaxStorageSlotsTotal` (§6.2), `RpcFilterMap` expiry (§11.9) and the §14.5 geth column. | [V: geth v1.17.10 internal/ethapi/api.go:58, :638-643; eth/filters/filter_system.go:53; rpc/websocket.go:41; rpc/errors.go:62; internal/ethapi/errors.go:113] |
| F43 | geth unescapes `jsonrpc` through `encoding/json` before comparing it with `"2.0"`, and checks every frame with `json.Valid`, which rejects a leading BOM and trailing content. It also unescapes `method`. | The escaped-`jsonrpc` and leading-BOM behaviours are verified for geth; `MethodEscaped` is safe to forward raw under `Geth` (§6.6). | [V: geth v1.17.10 rpc/json.go:84-86, :349, :441-447] |
| F44 | geth's struct logger (`tracer` absent) treats `limit` 0 as unlimited, and emits one entry per executed opcode whatever `disableStack` and `disableStorage` say. `overrides` changes the chain rules a trace runs under. | `TraceOutputUnbounded` and `TraceChainOverride` (§9.4). | [V: geth v1.17.10 eth/tracers/logger/logger.go:49, :293] |

### 3.2 Lessons from the reference code

The design keeps these ideas: range pointers into one pooled payload, matching keys by length and then bytes, presence bitmasks, lazily cached typed facts, and single-byte classification enums.

These defects are ruled out:

| # | Defect | Consequence | Ruled out by |
| --- | --- | --- | --- |
| D1 | Classifies the method from raw escaped bytes | `"eth_s\u0065ndRawTransaction"` classifies as Unknown while the node executes `eth_sendRawTransaction` | §6.3 |
| D2 | Matches call-object keys raw and case-sensitively | `"To"` and `"t\u006f"` evade extraction; geth uses them | §6.3, I7, §6.6 |
| D3 | Does not detect duplicate keys | Last-wins in Go | I5, I7 |
| D4 | Skips non-object batch items | Inspected bytes differ from forwarded bytes | §6.7 |
| D5 | Does not check trailing bytes | `{…}garbage` is accepted | I3 |
| D6 | Read-only check compares enum order; method table incomplete | Fail-open | §8 |
| D7 | Loses id fidelity | Wrong correlation | §7.3 |
| D8 | Breaks batch framing | Clients cannot parse responses | §11.5 |
| D9 | Returns buffers uncleared; use-after-dispose is only asserted | Cross-request exposure | §5.3, §5.5 |
| D10 | Uses Bitcoin error codes | Wrong semantics | §11.8 |
| D11 | Trusts Content-Length for allocation; copies the body twice | Memory exhaustion | §5.6 |

## 4. Architecture

### 4.1 Components

```mermaid
flowchart LR
  subgraph Core
    PR[RpcPayloadReader] --> P[RpcParser]
    REG[RpcMethodRegistry] --> P
    EXT[IRpcParamExtractor / EvmParamExtractor] --> P
    P --> ENV[(EnvelopeState: payload · arena · messages · fields · facts · dispositions · actions)]
  end
  subgraph EVM
    F[EvmFacts] & TD[EvmTypedData] & RT[EvmRawTransaction] & RV[EvmResultReader] --> ENV
  end
  subgraph Compose
    RW[RpcRequestWriter] 
    FB[RpcForwardBuilder → RpcForwardPlan]
    BM[RpcBatchMerger]
    CN[RpcCanonicaliser]
    RD[RpcRedactor]
  end
  subgraph Pipeline
    PL[RpcPipeline: interceptors + middleware]
  end
  subgraph Events
    EH[RpcEventHub → IRpcEventSink · RpcEventSource · Meter · ActivitySource]
  end
  subgraph Transport
    H[HttpRpcTransport]
    WC[RpcWebSocketClient]
    WS[RpcWebSocketServerConnection]
    WX[RpcWebSocketConnection]
  end
  H --> PL
  WC --> PL
  WS --> PL
  BM --> PL
  WC --> WX
  WS --> WX
  P -.-> EH
  PL -.-> EH
  H -.-> EH
  WX -.-> EH
```

### 4.2 Folder and namespace layout

The map lists every public type and every internal type the specification names elsewhere; other internal types are implementation detail. Types of later phases are listed with their phase.

```text
src/EccentricWare.Web3.RPC/
  Core/            RpcEnvelope, RpcMessage, JsonRange, RpcProtocol, RpcDirection, statuses, flags, RpcParseError,
                   RpcParseResult, RpcParseContext, RpcOptions, RpcFlagSets, StatusRank (internal), JsonGrammar (internal),
                   RpcByteSegments (Pending)
  Buffers/         RpcBufferPool, PooledBufferWriter; internal: EnvelopeState, RpcArena, PooledList<T>, SpillTable,
                   BoundedObjectPool<T>, SmallBufferPool, LargeBufferPool; PayloadGeometry and PayloadView (Pending);
                   RpcBudgetScope, RpcDrainStatus (P5)
  Ingest/          RpcPayloadReader, RpcIngestOptions; internal: StreamReadOperation, ReadTimeLimits, IRpcPayloadParseStep
  Parsing/         RpcParser, RpcParserOptions, RpcProfile, RpcDialect, RpcDialectInfo, RpcParserLimits; internal:
                   JsonTokenizer (§6.1), JsonKeyMatcher, JsonUnescaper, GoFold, DuplicateKeySet, RequestWalkScratch,
                   MessageWalk, RpcRequestWalk, BatchIds, RpcParseEvents
  Methods/         RpcMethodRegistry(+Builder) (ships empty from P1), RpcMethodId, RpcMethodFlags, RpcIntent, RpcCost,
                   RpcRiskLevel, RpcParamSchema, RpcParamKind, RpcResultSchema, RpcSubscriptionInfo;
                   RpcMethodDescriptor, RpcPrefixRule (P2)
  Fields/          RpcField, RpcFieldId, RpcFieldFlags, RpcFact, RpcFactStatus, IRpcParamExtractor (P3)
  Evm/             EvmLimits; EvmMethods, EvmParamExtractor, EvmFieldIds, EvmGrammar, EvmFacts, EvmBlockId, EvmFeeCaps,
                   EvmCalldata (P2, P3)
  Evm/RawTx/       EvmRawTransaction, EvmBlobNetworkWrapper, EvmSigningHash, EvmSignatureBounds, IEvmSignatureRecovery (P3)
  Evm/TypedData/   EvmTypedData, EvmTypedDataView, EvmTypedDataPath, EvmTypedDataHasher, IEvmTypedDataRecogniser, recognisers (P4)
  Evm/Results/     EvmResultReader, EvmBlockView, EvmHeaderView, EvmTransactionObjectView, EvmReceiptView, EvmLogEnumerator, … (P5)
  Solana/          SolanaFieldIds (reserved), placeholder registration
  Writing/         RpcErrorWriter, RpcBatchWriter, RpcErrorCode, RpcErrorMapping, RpcWriteStatus, RpcJsonOutput (internal);
                   RpcRequestWriter, EvmCallObjectWriter, RpcResponseWriter, RpcIdAllocator (P5)
  Proxy/           ForwardBody, ForwardIdMode, UpstreamErrorPolicy; RpcForwardBuilder, RpcForwardOptions, RpcForwardPlan,
                   RpcBatchMerger, RpcPlanResponse, RpcMergeResult, RpcCanonicaliser, RpcRedactor, RpcFilterMap (P5)
  Correlation/     RpcCorrelationStatus; RpcExpectation, RpcCorrelator (P5)
  Pipeline/        RpcInterceptorFailurePolicy; RpcPipeline(+Builder), IRpcRequestInterceptor, IRpcResponseInterceptor,
                   IRpcNotificationInterceptor, IRpcTransportMiddleware, hook contexts, RpcExchangeItems,
                   RpcInterceptorOptions; internal: RpcExchangeDeadline (P5, P6)
  Diagnostics/     RpcEventHub(+Builder), IRpcEventSink, RpcEvent, RpcEventId, RpcEventLevel, RpcEventCategory, RpcStatusKind;
                   internal: RpcEventCatalogue, RpcEventRateLimiter, ExchangeIdCounter (private nested; Pending); RpcEventRecord,
                   RpcChannelEventSink, RpcEventSource, RpcTelemetry (P6, P8)
  Transport/       RpcTransportStatus; IRpcTransport, RpcOutboundRequest, RpcOutboundBody, RpcTransportResult,
                   RpcEndpoint, IRpcRequestAuthenticator, RpcUriRedactor (P6)
  Transport/Http/  HttpRpcTransport, HttpRpcTransportOptions, RpcSegmentedContent (P6)
  Transport/WebSockets/ RpcWebSocketConnection, RpcWebSocketClient, RpcWebSocketServerConnection, RpcWebSocketOptions,
                   RpcSubscriptionRegistry, RpcSubscriptionMap (P7)
```

Namespaces follow the folders. `Core/` types live in the root namespace `EccentricWare.Web3.RPC`. Every Appendix F enumeration and value without a phase marker already ships in P1, in the folder of the types that use it (for example `EvmViewStatus` in `Evm/Results/`, `RpcBackpressurePolicy` in `Transport/WebSockets/`). Appendix F marks the enumerations and values Draft 0.8 adds with the phase that brings them.

**Layering exceptions**. Lower folders depend on no higher folder, with two accepted back-edges:
- `Buffers` → `Parsing` and `Ingest`: `EnvelopeState` holds the request walk's scratch (`RequestWalkScratch`) and its stream-read operation (`StreamReadOperation`), so a warm state parses and reads a stream without allocating (§5.7). Typing them as an interface would move the dependency into a cast at every use.
- `Core` → `Parsing` and `Writing`: `Core` holds types that Appendix F and §7 place in the root namespace but that name parser and writer types (`RpcOptions`, `RpcEnvelope.CopyTo` returning `RpcWriteStatus`).

### 4.3 Dependencies

- `EccentricWare.Web3.DataTypes` in its first release without EF Core. The version range is `[that version, next major)`, and the exact numbers are set when that release ships (§4.4, R10).
- BCL only otherwise:
  - `System.Net.Http` and `System.Net.WebSockets`;
  - `System.Threading.Channels`;
  - `System.Diagnostics` (`ActivitySource`, `Meter`) and `System.Diagnostics.Tracing` (`EventSource`);
  - `System.TimeProvider`, for testable time.
- No logging framework. Logging integrates through event sinks (§13).

The library reads JSON with its own non-throwing tokeniser (§6.1) and writes it as bytes (§11.2), so it uses no reader or writer from `System.Text.Json`. The one open case is §10.5 streaming validation, which P5 settles.

### 4.4 Removing the EF Core dependency

**Requirement:** neither the library nor any consumer of its package receives `Microsoft.EntityFrameworkCore`.

**Verified constraint** [V: probe against DataTypes 2.1.0 and .NET 10.0.115]: `DataTypes` 2.1.0 declares EF Core as a dependency.
- Excluding EF Core (`ExcludeAssets="all" PrivateAssets="all"`) removes only `Microsoft.EntityFrameworkCore.dll` from this project's output.
- EF Core's own graph still flows (EF Abstractions and eight `Microsoft.Extensions.*` assemblies).
- Consumers of a packed library still receive all of EF Core.

**Plan:**
1. In `DataTypes` (same owner), move the EF value converters into `EccentricWare.Web3.DataTypes.EntityFrameworkCore` and release `DataTypes` without EF Core.
2. This library references that release. CI asserts G6 against the packed `.nuspec` and a consumer `deps.json`.
3. Until step 1 ships, the projects in this repository may use the exclusion so that tests and benchmarks run. The release workflow tolerates exactly the 10 known packages listed in `scripts/g6-known-violations.txt` and fails on any other forbidden dependency (§16.4). The maintainer waived the strict gate on 2026-12-22 so that 0.1.0 can publish; the package README warns consumers that EF Core arrives transitively, and the waiver ends when `DataTypes` ships without EF Core.

### 4.5 Threading model

- **Shareable:** `RpcParser`, `RpcMethodRegistry`, the options objects, `RpcBufferPool` and, from P5, `RpcBudgetScope` (every member is thread-safe), `RpcErrorMapping` (immutable), `RpcPipeline`, `RpcEventHub` and the transports are immutable or internally synchronised.
- **Not thread-safe:** an envelope, including its read members, because fact access mutates its cache. One envelope belongs to one logical request path. It may cross `await` boundaries; spans taken from it may not. A `PooledBufferWriter` has one owner at a time; only its `Dispose` may be called from several threads.
- **Interceptors and sinks** are shared singletons and MUST be thread-safe.

### 4.6 Configuration model

`RpcOptions` is an immutable aggregate, validated once when built. `RpcOptions.Builder.TryBuild(out RpcOptions? options, out IReadOnlyList<string> errors)` returns the options or the list of validation errors, and never throws on a configuration error.

| Member | Type | Section |
| --- | --- | --- |
| `Request` | `RpcParserOptions` (`Profile`, `Dialect`, `Limits` as `RpcParserLimits`, `Evm` as `EvmLimits`; `TypedDataLimits` from P4) | §6 |
| `Response` | `RpcParserOptions`. Until P5 it holds the request profile rows and `RpcParserLimits.ResponseDefault`; only its `MaxPayloadBytes`, `MaxArenaBytes` and `MaxBatchItems` are read before P5. | §10 |
| `Ingest` | `RpcIngestOptions` | §5.6 |
| `Pool` | `RpcBufferPool` (default `RpcBufferPool.Shared`: unlimited budget, §5.8) | §5.5 |
| `Events` | `RpcEventHub`, built by `TryBuild` from the `RpcEventHub.Builder` passed to `UseEvents`, so each `RpcOptions` has its own hub and its own rate buckets (§13.3) | §13 |
| `Time` | `TimeProvider` (default `TimeProvider.System`) | all timeouts |

`TryBuild` also rejects:
- any null member;
- `Response.Limits.MaxBatchItems` below `Request.Limits.MaxBatchItems`;
- an events builder whose `UseTimeProvider` clock differs from `Time`;
- **Pending:** a `MaxKeyBytes`, `MaxIdBytes` or `MaxMethodBytes` above the caps of the configured pool's payload geometry (§5.10.4).

From P5, `RpcOptions.MaxExchangeBytes` reports E, the per-exchange maximum of §5.8, computed from the `Request` and `Response` limits with the §14.5 defaults for the forward options. It is read-only; `RpcBudgetScope` uses it for its default (§5.5.3). A consumer that raises `MaxExchangeResponseBytes` or `MaxUndrainedOutputBytes` sizes its scopes explicitly.

The parser, transports and proxy helpers take the same `RpcOptions` and `RpcMethodRegistry` instances. **Each envelope records the identity of the registry that parsed it, and the profile and dialect it was parsed with** (from P5). The forward builder, canonicaliser and merger read the profile and dialect from the envelope, never from separate arguments. The correlator and the merger reject mixing registries (`RegistryMismatch`), because `RpcMethodId` values are local to a registry.

## 5. Memory and ownership

### 5.1 Principles

1. **One logical payload per envelope.**
   - **Today:** an owned payload is one pooled array; a borrowed payload is the caller's memory.
   - **Pending:** an owned payload over 64 KiB is held as payload chunks (§5.10); payloads of at most 64 KiB and every borrowed payload stay one span.

   Each source byte is read from the caller's span, sequence or stream exactly once. Later copies (stream growth today, and guards once §5.10 lands; §5.10.3) copy the library's own buffer, never the source again. The borrowed overloads copy nothing.
2. **The envelope owns everything derived from the payload**: messages, fields, facts, arena, dispositions, response actions and per-message error offsets. `Dispose` releases all of them.
3. **`JsonRange` carries no lifetime.** All dereferencing goes through the envelope, which checks bounds against logical lengths and checks the generation.
4. **The unified address space** (§5.2) lets arena data be referenced exactly like payload data.
5. **Bounded, exact pooling.** Every buffer comes from one `RpcBufferPool`. Pools are exact (§5.3), retention never trims, and §5.8 gives the total bound.

### 5.2 Unified address space and arena

```text
[ payload: 0 .. PayloadLength-1 ][ arena: PayloadLength .. PayloadLength+ArenaReserved-1 ]
                                   arena chunk 0 | arena chunk 1 | … | dedicated arena chunk (large item) | …
```

- **Arena chunks:** pooled arrays of 4 KiB, doubling up to 256 KiB. An item over 64 KiB (65,536 bytes) gets a dedicated arena chunk.
- **Contiguity:** an arena item is contiguous within one arena chunk, and arena chunks never move, so spans and borrowed views stay valid until `Dispose`.
- **Arena chunk table:** a pooled, growable array of `(virtualStart, array, used)`, sorted by `virtualStart`. Resolution is a binary search.
- **Ranges:** an arena range MUST lie within the used part of one arena chunk. A range MUST NOT span the payload and the arena. **Pending:** a payload range may span payload chunks. Any other range is rejected (`Slice` throws `ArgumentOutOfRangeException`, `CopyTo` returns `InvalidArgument`).
- **Limits:** `MaxArenaBytes` is set per direction (§6.2: 8 MiB for requests, 16 MiB for responses). It bounds the **reserved** capacity of arena chunks, not the bytes committed: the unused tail of every abandoned arena chunk counts, so up to about a quarter fewer bytes can be usable. This fails closed. The arrays behind arena chunks are rounded up to powers of two and charged at that length, so the memory an arena holds and charges can approach 2 × `MaxArenaBytes`. The arena keeps its base offset plus its reservation below 2³⁰, and options validation enforces `MaxPayloadBytes + MaxArenaBytes < 2³⁰`, which keeps all range arithmetic well inside `int`. A rent beyond either limit, or a budget refusal, gives `ArenaExhausted`.
- **Contents:** unescaped strings; decoded byte strings (calldata, raw transactions); unwrapped blob transactions; signing payloads; nested typed-data documents; disposition and response-action payloads (§11.3, §12.3); merge scratch. Duplicate-key storage is **not** in the arena (§6.3).

### 5.3 Envelope handle and pooled state

```csharp
public readonly struct RpcEnvelope : IDisposable, IEquatable<RpcEnvelope>
{
    private readonly EnvelopeState? _state;   // pooled, internal, sealed
    private readonly long _generation;
    public bool IsValid => _state is not null && Volatile.Read(ref _state.Generation) == _generation;   // computed: keeps the handle 16 bytes
}
```

#### 5.3.1 The state pool

`EnvelopeState` objects come from a bounded, **exact**, lock-free pool (`BoundedObjectPool<T>`). The same pool type serves every byte-array class (§5.5).

- **Structure:** C slots (`RpcBufferPool.EnvelopeStateCapacity`, default 4 × `ProcessorCount`, range 1 to 2²⁰), split across min(`ProcessorCount`, C) stripes. Each stripe has two Treiber stacks of slot indexes, `Full` and `Free`. Each head is one 64-bit word, a 43-bit tag and a 21-bit index, and every successful compare-and-swap on a head increments its tag. A thread works on its home stripe (`GetCurrentProcessorId() % stripes`) first, then the others.
- **Slot layout.** Stripe heads are padded (384 B per stripe). **Today** the slot array (8 B per slot on 64-bit) and the `next` array (4 B per slot) are dense, so neighbouring slots used by different cores share cache lines; slots migrate between stripes as objects move, so per-stripe runs cannot be padded. **Pending:** in a pool of at most 16,384 slots, each slot's object reference and its `next` link MUST each occupy their own 64-byte region: `SlotStride` = 64 / `IntPtr.Size` (8 on 64-bit, 16 on 32-bit) and `NextStride` = 16, with slot i at element i × stride in every access (construction, `Count`, rent, return, push and pop). Two words 64 bytes apart never share a 64-byte line, whatever the array's base alignment. A pool above 16,384 slots keeps the dense layout (stride 1), so padding adds at most 2 MiB of metadata to any pool (16,384 × 128 B), and the payload-chunk class at its maximum retention (2,097,151 slots) does not grow by 256 MiB. The padding costs at most 128 B per slot (§5.8, R<sub>states</sub>). The double collect, the tags and exactness are unchanged.
- **Open for R-F**. R-F MAY keep a payload array on the state, which changes retention and budget charging, or use a pool of permanent slots, which needs a new exactness argument. Each needs its own decision before it lands.
- **Exactness:** a rent MUST miss only when every `Full` stack was empty at one instant, and a return MUST drop only when every slot was taken (full, or held by an operation in transit). Both are confirmed by a double collect of all heads: a scan that finds every head empty reads every head again and misses only if no word changed. Near a full pool, a return can drop while the pool momentarily holds fewer than C objects, but only when more than C objects are in circulation.
- **Outcomes:** a miss allocates one state. A drop calls the drop callback, which for states calls `GC.SuppressFinalize`.
- **Corruption:** a slot that is not as its stack says, or a head index out of range, can follow only a bug. It is counted (`CorruptSlots`), treated as a miss or a drop, and never thrown or spun on.
- **Double returns:** the pool does not detect an object returned twice; two renters would then share it. States are protected by the lease (§5.3.3). Byte arrays rely on every library release path returning each array exactly once (§5.5.6).
- **Guarantee:** a state rent allocates nothing while live envelopes ≤ C.

#### 5.3.2 Generation check

- Every member reads `_state.Generation` with `Volatile.Read` (64-bit reads must not tear on 32-bit platforms) and compares it with `_generation`. A mismatch throws `ObjectDisposedException`, in Release builds too.
  - **By-value members** (the indexer, `TryGetField`, facts, statuses) work as a seqlock: check the generation, copy the value, check again, and throw if it changed. A stale handle therefore never *returns* data from a recycled state, even under concurrent misuse.
  - **Spans, `ref readonly` results and `GetPayload`** are checked when taken. They are protected only against sequential misuse (R6).
- **Dispose:** `Dispose` claims the state by `Interlocked.CompareExchange(ref Generation, _generation + 1, _generation)`. Only the winner releases the state, so double or concurrent disposal is safe: every losing call returns without effect. The generation is 64-bit and does not wrap.
- **Copies:** copies of the handle share the state. After any copy is disposed, every copy is invalid.
- **Residual hazard:** spans and `ref readonly` values taken *before* `Dispose` still point into returned buffers. C# cannot prevent this. Under a concurrent `Dispose`, they can show another tenant's bytes.
  - Returned buffers are poisoned with `0xDB` when the AppContext switch `EccentricWare.Web3.RPC.PoisonReturnedBuffers` is on. It defaults to on in Debug builds of the library and off in Release builds; the test and fuzz projects set it on in every configuration, and a test asserts that it is on.
  - The fuzz harness asserts that nothing reads after dispose.
  - There is no public `Memory<byte>` or `ReadOnlySequence<byte>` accessor, because heap memory escapes every compiler check. Consumers copy with `CopyTo` (§7.2), and transports use an internal, generation-checked lease or own the bytes (§14.1).

#### 5.3.3 Lease, finaliser and resurrection

- **Lease:** every release of a state (the winner of a handle's dispose swap, an internal recycle of a state no handle was issued for, and the finaliser) MUST first claim the state's lease by compare-and-swap. A second claim on the same lease is ignored and counted (`DuplicateStateReleases`), so a state is released and pooled at most once per rent. `Rent` reopens the lease; the callers close the remaining window themselves (the handle's generation swap; the stream read's version-tagged recycle).
- **Finaliser:** a rented state that becomes unreachable returns its buffers and budget from its finaliser. That covers a leaked envelope, and a stream read abandoned at its deadline whose stream never completed. The finaliser claims the lease first, advances the generation (so a resurrected handle fails its check), never throws, and **never** puts the state back in the pool. Pooled states are reachable from the pool, so their finaliser never runs in steady state.
- **Resurrection:** a state the collector has found unreachable MUST NOT be pooled again. The state holds a short weak reference to itself (`trackResurrection: false`, F40); release and rent both check it. A state whose reference is cleared releases its resources, suppresses its finaliser and is dropped. So a consumer finaliser that disposes an envelope cannot let the state's queued finaliser release another tenant's buffers.
- **Consumer rule (§15.3 rule 10):** consumers MUST dispose envelopes from ordinary code, not from a finaliser or work a finaliser starts. The library tolerates it at the cost of one state allocation; the envelope holds its buffers and budget until the collector runs.
- **Suppression:** states the pool drops, and resurrected states, call `GC.SuppressFinalize`.
- **Runtime assumptions:** the rule relies on F40. A test checks both properties deterministically on CoreCLR, and the Native AOT smoke app checks them on AOT; each runtime major MUST re-run both. If `SuppressFinalize` ever failed to stop a queued finaliser, that finaliser would find the lease released and do nothing.

### 5.4 Tables and exact layouts

**`JsonRange`**: 8 bytes, `int Offset`, `int Length`.

**`RpcMessage`**: a `readonly struct` with `[StructLayout(LayoutKind.Sequential)]`, exactly **72 bytes** (asserted by a test).

| Offset | Field | Type |
| --- | --- | --- |
| 0 | `Range` (whole object) | `JsonRange` |
| 8 | `MethodRange` (unescaped name; points into the arena if the name was escaped) | `JsonRange` |
| 16 | `ValueRange` (`params`, `result` or `error` token) | `JsonRange` |
| 24 | `IdRange` (raw id token; empty if there is no id or it is not exposed, §7.1) | `JsonRange` |
| 32 | `FieldPresence` (bit n ⇔ protocol field ordinal n < 64 is present and non-null) | `ulong` |
| 40 | `Flags` | `RpcMessageFlags` (`ulong`) |
| 48 | `FieldStart` | `int` |
| 52 | `ErrorCode` (`error.code` on error responses) | `int` |
| 56 | `MethodFlags` (copied from the descriptor) | `RpcMethodFlags` (`uint`) |
| 60 | `MethodId` (0 = none) | `RpcMethodId` (`ushort`) |
| 62 | `FieldCount` | `ushort` |
| 64 | `Kind` | `RpcMessageKind` (`byte`) |
| 65 | `IdKind` | `RpcIdKind` |
| 66 | `ValueKind` | `RpcValueKind` |
| 67 | `ParamsShape` | `RpcParamsShape` |
| 68 | `Intent` | `RpcIntent` |
| 69 | `Cost` | `RpcCost` |
| 70 | `RiskLevel` | `RpcRiskLevel` |
| 71 | `Status` | `RpcMessageStatus` |

Whether the method matched exactly or by prefix rule is a property of its descriptor (`RpcMethodDescriptor.IsPrefixRule`, §8.2), so it needs no field here.

**Failed messages**. A message whose `Status` is not `Success` is stored cleared, so no accessor (§7.2) and no event (§13.4) can expose a decoy method or params:
- `MethodRange` and `ValueRange` are empty; `MethodId`, `FieldStart`, `FieldCount` and `FieldPresence` are 0;
- `ValueKind` is `None` and `ParamsShape` is `Absent`; `Kind` is `Invalid`;
- the classification is the constant unmatched one (§8.3, row (none)) and no registry lookup runs: `MethodFlags` is `Unlisted`, `Intent` is `Unknown`, `Cost` and `RiskLevel` are `High`, and the message carries `OpaqueParams`;
- `Range` keeps the raw item, for logs only: its bytes may hold the decoy, so it is never forwarded;
- `Flags` are kept, for example `MethodFoldVariant`, `MethodEscaped`, `ParamsScalar` and `DeferredExtraction`, so policy and logs can still see what was notable. A flag is a bit, so it never carries the method name;
- `IdRange` follows §7.1: it is set only when the id's own token was valid. `IdKind` is `None` whenever `IdRange` is empty (**Pending**: today `IdKind` keeps the kind of the first `id` member when a later duplicate clears `IdRange`).

**`RpcField`**: 16 bytes.

| Offset | Field | Type |
| --- | --- | --- |
| 0 | `Range` | `JsonRange` |
| 8 | `Id` | `RpcFieldId` (`ushort`) |
| 10 | `Flags` | `RpcFieldFlags` (`ushort`) |
| 12 | `FactIndex` (0 = no fact yet) | `ushort` |
| 14 | `ParamIndex` (255 = not positional) | `byte` |
| 15 | `TokenKind` | `RpcTokenKind` (`byte`) |

**`RpcFact`**: 48 bytes, explicit layout.
- Offset 0: `RpcFactKind` (`byte`). Offset 1: `RpcFactStatus` (`byte`).
- Offsets 2 to 7: kind-specific header bytes. `EvmBlockId` uses them for its kind, tag and `requireCanonical`.
- Offset 8: an overlapped payload, legal because every member is unmanaged (F17): `Address` (40), `uint256` (32), `Hash32` (32), `FunctionSelector` (4), `ulong`, or an arena `JsonRange`.
- Byte strings are always arena ranges, never `HexBytes`.
- Tests assert `!RuntimeHelpers.IsReferenceOrContainsReferences<T>()` and the sizes for every overlapped `DataTypes` type. A `DataTypes` minor release that added a reference field would fail CI instead of failing to load. The fallback is a raw 40-byte `[InlineArray]`, reinterpreted with `Unsafe.As`.

**Field ids:** `RpcFieldId = (protocolCode << 8) | ordinal`, with `RpcProtocol.Evm = 1` and `Solana = 2` (Appendix F). Ordinals below 64 have presence bits. Higher ordinals are found by scanning the message's field slice.

**Side tables per envelope** are rented lazily from `ArrayPool<T>.Shared`. **Today** they are **not** charged to the byte budget, and the parser limits bound them. **From P5**, every side-table array longer than `MaxRetainedTableBytes` (128 KiB) is charged to the budget while rented, and released when the array is returned; a refusal gives message `ArenaExhausted` during the walk, or payload `ResourceExhausted` where §5.5.3 lists the refusal as a payload one. Such arrays then count in L, not T<sub>live</sub> (§5.8). The tables are:
- messages (`RpcMessage[]`);
- fields (`RpcField[]`);
- facts (`RpcFact[]`, cleared on return);
- per-message error offsets (`int[]`, for `GetMessageError`);
- the per-message error context (`bool[]`: whether an `InvalidEscape` was in a member name, §7.4; **Pending**: three contexts, §7.4);
- the arena chunk table (§5.2);
- **Pending:** the payload chunk table (`byte[][]`, §5.10.2);
- from P5: dispositions and response actions (`RpcDispositionEntry[]`, 16 bytes each: kind, code, and an arena range for the message or result).

**Table retention**. A pooled state MUST keep each side-table array of at most 128 KiB (`MaxRetainedTableBytes`) for its next tenant, within a table budget of 32 MiB (`TableRetentionLimit`) per buffer pool. A larger array, or one that would pass the budget, goes back to `ArrayPool<T>.Shared` on reset, which is not exact under contention (§5.7). A dropped or finalised state returns all its tables and releases their table-budget charge.

**Inline storage and per-state baseline.** `EnvelopeState` holds `[InlineArray]` storage for 1 message, 24 fields, 4 facts and 1 error offset (from P5, 1 disposition), so a single call usually rents only its payload. A warm state also keeps, outside the byte budget:
- its walk scratch: 8 duplicate-key baselines of 2,944 B each, the 256-byte key-unescape scratch, and depth stacks and per-depth counters sized for the deepest `MaxDepth` it has walked (reallocated when a later walk needs more);
- its stream-read operation (§5.6): one-byte probe array, one deadline CTS, and one `ITimer`, re-created when the `TimeProvider` changes;
- the batch-id hash tables (unbudgeted arrays kept with the walk scratch);
- its retained side tables.

At default limits a warm state holds about 25 KiB plus its retained tables. A state that has walked a depth limit d above 64 also keeps D(d) bytes of depth stacks (§5.8), about 84 KiB at d = 4,096.

### 5.5 Pools and hygiene

#### 5.5.1 Small pool (16 B to 1 MiB)

**Default:** a `SmallBufferPool` owned by the `RpcBufferPool`.
- One exact, striped pool (§5.3.1) per power-of-two size class from 16 B to 1 MiB.
- A class keeps at most max(C, min(4C, 4 MiB / class length)) arrays, so every class keeps at least one buffer per pooled state.
- A miss allocates a zeroed array of the class length, so a new array never exposes old process memory.
- With a budget, the arrays the default small pool keeps MUST NOT total more than `MaxOutstandingBytes`; a return that would pass it drops the array.
- The pool never trims: retention follows the historical peak (§5.8).
- Worst-case retention: 142,602,240 B (136 MiB) at C = 64, 545,243,136 B (520 MiB) at C = 256, 1,082,097,664 B (1,032 MiB) at C = 512 and 2,155,806,720 B (2,056 MiB) at C = 1,024; in general about C × 2 MiB for the classes from 32 KiB to 1 MiB plus up to max(4 MiB, C × class length) for each smaller class. §5.8 gives the figures with the Pending retention of §5.10.9.
- **Classes above 64 KiB** (open): whether the 128 KiB to 1 MiB classes keep fewer than C arrays is decided on the rents per class above 64 KiB over the full benchmark suite and over each gated row, at the performance stage of the segmented-payload work (§21). Until then the retention above holds. The options are: A, keep it; B, these classes keep min(C, 16) arrays (30 MiB on any host; the §5.8 totals with the Pending retention become L + 452, L + 468 and L + 491 MiB at C = 64, 256 and 512); C, a total small-pool retention cap, which needs its own figure because a cap of 256 MiB would sit below R<sub>small</sub> with the Pending retention at C = 64 (260 MiB) and so also trim payload-chunk retention. If B is chosen, the class capacity for lengths above 65,536 changes and §5.8 is updated.

**Supplied pool:** an `ArrayPool<byte>` passed as `smallPool` replaces the default.
- Its retention is its own; the budget does not cap it.
- It keeps the zero-allocation guarantee only if its rents never allocate while it holds a buffer of the size asked for. Pools from `ArrayPool<byte>.Create` qualify; `ArrayPool<byte>.Shared` does not (its per-core stacks are not exact under contention).
- An array shorter than asked is returned to it untouched and the rent is refused.

#### 5.5.2 Large pool (2 MiB to 1 GiB)

A bounded pool with one power-of-two class per length from 2 MiB to 1 GiB.
- It keeps up to `LargeBufferRetention` arrays per class (default 4, range 0 to 1,024), for classes up to `MaxRetainedBufferBytes` (default 32 MiB, range 2 MiB to 1 GiB).
- Classes above `MaxRetainedBufferBytes` are allocated on every rent and dropped on return.
- Large-pool retention is not charged to the budget. Its default worst case is 4 × (2 + 4 + 8 + 16 + 32) MiB = 248 MiB.
- A rent of exactly a power of two gets an array of exactly that length; any other length rounds up (F30), so a payload limit never costs an array above the limit rounded to a power of two.
- **Pending:** payloads and writer segments no longer use the large pool. It keeps serving dedicated arena items over 1 MiB, duplicate-key growth above 1 MiB, the batch-id canonical buffer above 1 MiB, and writer oversize segments above 1 MiB (§5.10.8). Its default stays 32 MiB until the segmented writer lands; it is then reviewed against measured evidence.

#### 5.5.3 Budget

`RpcBufferPool.MaxOutstandingBytes` (default `long.MaxValue`, unlimited) caps **live** rented bytes, charged by `array.Length`, not by the requested size.

| Charged | Not charged |
| --- | --- |
| Payload buffers (and, pending, payload chunks) | Envelope states and their inline storage |
| Arena chunks | Side tables (§5.4), except, from P5, arrays above 128 KiB |
| Duplicate-key storage beyond its baselines | Duplicate-key baselines, depth stacks, walk bookkeeping |
| The batch-id canonical buffer | Stream-read operations, CTSs, timers |
| `PooledBufferWriter` buffers (pending: segments), including output held for a slow destination (§5.9) | Retention of every pool (§5.8) |
| Transport buffers (P6, P7) | |
| From P5: side-table arrays longer than 128 KiB (§5.4); typed-data hashing scratch (from P4, §9.11) | |

Duplicate-key growth briefly holds the old and the new array, so it is refused at about two-thirds of the remaining budget.

**Exactness.** `OutstandingBytes` is a single word, exact at the instant it is read, with B set or unlimited. With B unlimited every rent and return still adds to that word with one `Interlocked.Add`; a per-core settlement that would remove it was declined because it would make the value approximate under concurrency. That cost stays open for R-F, to be revisited only with a design that keeps the value exact. With B set, the global compare-and-swap is required for exactness; charging in quanta would let refusals come early, a semantic change that also stays open for R-F.

**Budget scope** (from P5). An `RpcBudgetScope` is a sub-budget charged alongside the pool. It is passed in `RpcParseContext.BudgetScope`, `RpcOutboundRequest.BudgetScope` and the merger.
- Constructor: `RpcBudgetScope(RpcBufferPool pool, long maxOutstandingBytes = 0)`. 0 selects the default, max(B / 16, E), where E is `RpcOptions.MaxExchangeBytes` (§4.6, §5.8). A value below E is allowed and documented: such a scope can never complete a maximum-size exchange. The constructor takes no `RpcOptions`, so P5 settles how the default obtains E (for example an overload that takes the options); the formula is fixed. With B unlimited the default is in effect unlimited, so a host that wants per-tenant caps without a pool budget passes an explicit value.
- A charge succeeds only if both the scope and the pool admit it. A refusal by either MUST leave both counters unchanged; the scope settles exactly once per rent and return, like the pool. Refusal statuses are those of the pool, below.
- With a scope present, each charge costs one more atomic operation on the scope's own word. Without a scope nothing changes.
- The scope also keys the per-tenant caps of P7 (`MaxPendingCallsPerTenant`, `MaxSubscriptionsPerTenant`, §14.5) and the per-tenant filter cap (§11.9).

**Small-body reserve** (from P5). With B set, the last 10% of B is reserved for small parses.
- A parse is **small** when its known total is at most 64 KiB: the declared length; else, for an in-memory source, the source length; else, for a stream without a declared length, the bytes received so far.
- Every charge of a small parse (payload, arena, duplicate-key storage, batch-id buffer) may use the whole of B.
- Charges of a parse that is not small, and of any `PooledBufferWriter` that has passed 64 KiB written, are refused once outstanding bytes would pass 0.9 × B.
- The reserve is keyed on the parse total, never on the size of one rent: once payloads are segmented (§5.10), every payload-chunk rent is 64 KiB.

**Fairness.** Without a scope, the library provides no per-tenant fairness: one tenant can exhaust B, an event bucket or a shared upstream connection's pending calls. Hosts that serve several tenants SHOULD give each tenant a scope and SHOULD bound per-tenant in-flight requests before parsing (§5.11, §15.2).

Refusals:
- during ingest: payload `ResourceExhausted`, with a `default` envelope;
- of the batch-id canonical buffer: payload `ResourceExhausted`, with a `default` envelope;
- any other refusal during parsing (arena, duplicate-key storage): message `ArenaExhausted`;
- during pooled writing: `RpcWriteStatus.ResourceExhausted` from the library's `Try*` writers; `PooledBufferWriter.GetSpan` and `GetMemory` throw `InsufficientMemoryException` to foreign callers (`IBufferWriter<T>` has no failure channel).

A refusal MUST leave `OutstandingBytes` unchanged. Every rent and return settles the budget exactly once, including when a supplied pool throws (§5.5.6). **Pending:** one path breaks this today: when a supplied pool hands back an array shorter than asked (or the budget refuses the difference) and then throws from `Return`, the reservation stays charged and `TryRent` throws.

#### 5.5.4 Clear on return

`ClearOnReturn` (default `true`) zeroes the region the caller used of every returned byte buffer: payload, intermediate growth buffers, arena chunks, duplicate-key storage, writer buffers, and transport buffers. With poisoning on (§5.3.2), the whole array is filled with `0xDB` instead. Borrowed payloads are never cleared.
- **`PooledBufferWriter` region.** **Today** it is the advanced bytes; bytes written into a span but never advanced are cleared only when poisoning is on. **Pending:** the region is every byte handed out through `GetSpan` or `GetMemory`. That is the full length of each writer segment of which any span was handed out, sealed segments' unused tails included; `Reset` and `Dispose` clear them before the segments are returned. The cost is the written bytes plus the unused tail of every such segment: at most 64 KiB per sealed ordinary segment, and the tail of any oversize segment.
- **Threat and cost**. Clearing protects against reads of pooled memory between a return and the next rent (another tenant's stale span before reuse, a process dump, a defect that reads past a logical length). It costs about 0.12 ms per 4 MiB cleared (F8), less once segmented payloads remove growth copies. Clearing on rent instead is rejected: invariant S5 (§5.10.3) and the segmented writer (§5.10.8) rely on every handed-out byte being cleared when it is returned. `ClearOnReturn = false` is unsafe for hosts that serve more than one tenant. The default stays `true`; R-F measures the on and off cost (§17.6).

Side tables:
- Reference-typed tables (the arena chunk table and, once payloads are segmented, the payload chunk table) MUST clear every used slot before their array is reused or returned, so no stale array stays reachable from a pooled or shared table.
- The fact table is cleared on return.
- The message, field, error-offset and error-context tables are not cleared. They hold offsets and metadata derived from the previous tenant's payload (flags, method ids, error codes); every reader is bounded by the table's count.
- Duplicate-key baselines are zeroed after each object (§6.3).

#### 5.5.5 Pool scope

Create one buffer pool per process or per listener and share it; never one per connection or request. Each instance keeps its own states, buffers and retention (§5.8). `RpcOptions.Default` uses `RpcBufferPool.Shared`, which has no budget; a deployment that accepts untrusted traffic SHOULD build its own pool (§5.8, §5.11). From P5, per-tenant limits use budget scopes over the shared pool (§5.5.3).

#### 5.5.6 Release discipline and failure semantics

Every library path that owns an array MUST detach it (clear its owning reference, by `Interlocked.Exchange` where two paths can race) before returning it, so no array is returned twice. A release that returns several arrays MUST attempt every return even when one throws, and rethrow the first exception afterwards.

| Event | Required behaviour |
| --- | --- |
| State-pool miss | Allocate one `EnvelopeState` with the objects it owns (arena, arena chunk list, weak self-reference; on first use, its walk scratch and stream-read operation). Nothing else allocates. |
| Byte-pool miss | Allocate exactly one zeroed array of the class length. |
| Table beyond retention | Rent from `ArrayPool<T>.Shared` (not exact; §5.7 precondition). |
| Budget refusal | The status of §5.5.3; `OutstandingBytes` unchanged; everything already rented for the operation returned once. |
| Supplied `smallPool.Rent` throws | The reservation is released, then the exception propagates to the caller. It is a fault in a consumer component, not input, so G5 does not apply. (Pending: a short array followed by a throwing `Return` leaves the reservation charged.) |
| Supplied `smallPool.Return` throws | `RpcBufferPool.Return` releases the charge in a `finally` block, so the budget is settled; the release continues with the remaining arrays and rethrows the first exception from `Dispose`; the state is not pooled, its kept tables go back first, and its finaliser finds the lease released. From a finaliser or timer callback, the exception is caught and dropped. |
| Concurrent or double `Dispose` | One winner releases (§5.3.2); every other call returns without effect. |
| Finaliser | Releases at most once per lease, never pools, never throws (§5.3.3). |
| Caller cancellation, deadline | §5.6. |
| Pending: payload-chunk rent fails part-way through a body | §5.10.6. |

### 5.6 Ingest (`RpcPayloadReader`)

| Source | Today | Pending |
| --- | --- | --- |
| `ROS<byte>` | Check the limit, rent one array, copy once | Above 64 KiB: payload chunks (§5.10.6) |
| `ReadOnlyMemory<byte>`, borrowed | No copy. The memory MUST outlive the envelope and stay **unmodified** (otherwise the forwarded bytes could differ from the inspected bytes). | Unchanged: one span at any length |
| `ReadOnlySequence<byte>` | Check the length, rent one array, `CopyTo` | Above 64 KiB: payload chunks (§5.10.6) |
| `Stream` (optional declared length) | Progressive read (below) | Chunked progressive read (§5.10.7) |

A negative `declaredLength` throws `ArgumentOutOfRangeException` (a caller error). **Rent order for the span and sequence sources:** today the payload array is rented and filled first, and the state is rented when the payload is attached. Once payloads are segmented (§5.10), that order is kept for a payload of at most S bytes; for a payload above S the state is rented first and each payload chunk is appended to it as it is rented (§5.10.6), so a failure part-way returns every payload chunk through the state.

**Progressive read** (**Today**, replaced by §5.10.7 when it lands):
- **Limit:** the read's limit is the declared length when one is given, else `MaxPayloadBytes`. A declared length above `MaxPayloadBytes` gives `PayloadTooLarge` before any rent.
- **First buffer:** min(declared ?? `InitialBufferBytes`, `TrustDeclaredLengthUpTo`, limit). Defaults: 16 KiB and 64 KiB. **Pending:** at most 16 KiB before the first data byte (§5.10.7).
- **Probe:** whenever the buffer is full, read up to 1 byte into the state's one-byte probe array (a stack byte cannot serve `ReadAsync`, which takes `Memory<byte>`).
  - No byte: the body has ended.
  - A byte below the limit: rent min(2 × capacity, limit), copy, store the byte, and clear and return the old buffer. Renting limit + 1 would double the array (F30), so the buffer never exceeds the limit.
  - A byte at the limit: `PayloadTooLarge` when the limit is `MaxPayloadBytes`, otherwise `PayloadTooLong`.
- **Statuses at the end:** fewer bytes than declared gives `PayloadTruncated`, unless none arrived, which gives `PayloadEmpty` (the lower value wins, §6.8).
- For borrowed memory, the parser caches the backing array and offset when `MemoryMarshal.TryGetArray` succeeds, which avoids a virtual `Span` call on every slice.
- The stream MUST signal the end of the body with a zero-length read (HTTP request and response body streams do).

**Time limits:** `MaxReadDuration` (default 30 s) and `MinDataRateBytesPerSecond` (default 4 KiB/s, after `DataRateGracePeriod`, default 2 s) use `RpcOptions.Time`. Breaching either gives `PayloadTimeout`. `MinDataRateBytesPerSecond = 0` disables both rate checks.
- **Data rate:** after the grace period the rate is checked two ways: the average since the start, and a sliding 2 s window measured in 250 ms steps. Each window that closes after the grace period MUST hold at least `MinDataRateBytesPerSecond × 2 s` bytes, so a body that bursts and then stalls breaches about 2 s after its last bytes. The window ignores the step in progress, so a sender can run up to about 11% under the nominal rate for a moment. A bursty sender whose bytes over any 2 s window fall below the rate is rejected, even when its average is above it.
- **Mechanism:** each `EnvelopeState` owns one `StreamReadOperation` (§5.7), with one reusable deadline CTS and one `ITimer`. The timer fires when the read would breach a limit if no more bytes arrived; its callback re-checks under the operation's gate. The read loop checks the same limits after every read that returns data.

**Deadline and quarantine**. The deadline cancels the read's token.
- A body stream that honours cancellation completes the read with `PayloadTimeout`.
- A body stream that ignores cancellation: the operation completes at once with `PayloadTimeout`, and quarantines what the stream can still write into. The buffer stays rented and charged to the budget, and the state stays out of the pool, until the late read returns (its result is discarded and the buffer returned, cleared) or, if it never returns, until the state's finaliser runs once the stream is unreachable. No buffer reaches another tenant while a stream can still write into it. **Pending:** quarantine holds only the in-flight payload chunk (§5.10.7).
- The timer acts only on the read it was armed for (a read sequence number). The caller-token callback acts only while its operation is active, and its registration is disposed, waiting for a running callback, before the state is reused. So a late callback never touches the next read on a reused state.
- A cancelled CTS cannot be reset, so the next read on that state allocates a new one (F35).

**Caller cancellation**. Only cancellation of the caller's own token throws `OperationCanceledException`, because that is the caller's action, not input. When both fire, the caller's cancellation takes precedence: if the caller's token is cancelled by the time the outcome is decided (the read completes, faults or is abandoned), the call throws `OperationCanceledException`, even if the deadline fired first.
- **Today:** caller cancellation cancels the read's token. A stream that honours it completes promptly; a stream that ignores it completes the call only at the deadline, up to `MaxReadDuration` later.
- **Pending:** caller cancellation MUST abandon the read promptly, exactly as the deadline does: the call completes with `OperationCanceledException` and the read is quarantined as above.

**Completion context.**
- **Today:** the operation runs continuations synchronously. A completion triggered by the caller's token runs the parse step and the caller's `await` continuation inside the consumer's own `Cancel()` call; a deadline completion runs them on the thread-pool thread executing the timer callback.
- **Pending:** a completion triggered by the caller's token or by the deadline MUST be dispatched to the thread pool through a cached work item (`IThreadPoolWorkItem`, allocated once per operation), so `Cancel()` never runs library parse steps or consumer continuations inline, and the dispatch allocates nothing. Completions of ordinary reads continue on the thread that completed the stream's read.

**Stream faults**.
- An `IOException` from the body stream (for example a client abort) gives `PayloadAborted`.
- So do an `InvalidDataException` (for example corrupt gzip or Brotli content from a decompressing stream) and an `OperationCanceledException` that neither the caller nor the deadline caused.
- A non-empty `AggregateException` whose inner exceptions are all I/O, data or cancellation exceptions maps as a bare exception would. An empty or mixed aggregate propagates unchanged; that does not breach G5, because it signals a fault in the consumer's stream, not input.
- Each of these gives `PayloadTimeout` instead when the deadline has fired.
- Every outcome returns every buffer the read rented, at once or, for a quarantined read, when the stream lets go of it.

**Encoding:** payloads are UTF-8. The library never decompresses; consumers that accept `Content-Encoding` cap the decompressed size first. When the host decodes the body (`Content-Encoding`), it MUST pass `declaredLength: null`, because `Content-Length` describes the encoded bytes. The `ParseRequestAsync` XML documentation and the package README say so (pending).

**Synchronous reads** (pending R-F). Today the deadline timer is armed and the caller's token registered before the first read. R-F MAY arm them only when a read first fails to complete synchronously, but only with a design that still bounds, by the deadline and the caller's token, a stream whose `ReadAsync` blocks synchronously. Without that bound the change is a behaviour change, so it is excluded from `contention-counters`.

### 5.7 Allocation budget (steady state)

**Steady state** means all of the following hold:
- warm-up has reached the measured workload's peak demand;
- live envelopes ≤ C;
- with the default small pool, live buffers in every small size class ≤ that class's capacity (§5.5.1); with a supplied small pool, that pool is exact (§5.5.1);
- every rented buffer above 1 MiB is ≤ `MaxRetainedBufferBytes`, with live buffers per large class ≤ `LargeBufferRetention`;
- retained side tables fit the 32 MiB table budget, and no table exceeds 128 KiB (§5.4);
- no stream read has been cancelled since warm-up;
- the runtime's one-time initialisations are complete, including the timer-queue locks (F39);
- every stream read on the pool uses the same `TimeProvider` (shortcut in `StreamReadOperation`: options with different clocks sharing one pool re-create a state's timer on each alternation);
- **Pending:** live payload chunks and writer segments ≤ the 64 KiB class capacity (§5.10.9), and writers are reused after `Reset`.

"0" in the table below means: no managed allocation in steady state on CoreCLR. Native AOT adds one 184 B allocation per state, on the first contended wait on its ingest gate (F39). Outside steady state, each miss allocates exactly what it lacks (one state with the objects it owns, one array, one table or one CTS) and nothing else allocates.

| Operation | Allocations |
| --- | --- |
| Parse (single call or batch within limits), classify, extract, facts, typed data, raw-transaction decode | 0 |
| Writers into a caller `IBufferWriter<byte>` or `PooledBufferWriter` | 0 |
| Dispositions, correlation, forward building, merging, canonicalising, redacting | 0 |
| Result views and enumerators | 0. Deep traces use per-reader depth scratch in the tokeniser, which replaces F6's allowance for `Utf8JsonReader` (§6.1). |
| Library async methods (`ParseRequestAsync`, `ParseResponseAsync`, transport sends) | 0. They are hand-written: each pooled `EnvelopeState` owns a `StreamReadOperation`, which is the `IValueTaskSource<T>` (through `ManualResetValueTaskSourceCore<T>`); transports use a pooled slot. Each operation has one reusable deadline CTS, reset with `TryReset`, and one `ITimer`, re-created when the `TimeProvider` changes. Caller tokens are hooked with `CancellationToken.UnsafeRegister`. The operation's gate is a `Monitor`, which allocates nothing managed on CoreCLR (F39). `PoolingAsyncValueTaskMethodBuilder` is not relied on, because it allocates under concurrency (F35). |
| A cancelled stream read (caller or deadline) | One CTS, replacing the cancelled one. A read cancelled by the caller also allocates the `OperationCanceledException` the call throws: a documented allocation on that failure path, not a steady-state cost. The deadline path completes with `PayloadTimeout` and allocates no exception of the library's own. Pending: the completion work item is cached per operation, so dispatch adds nothing. |
| Malformed JSON | 0 B. The non-throwing tokeniser reports `InvalidJson` as a status (R1). |
| Pipeline with no interceptors | 0 |
| Pipeline with interceptors | 0 from the library; whatever the interceptors allocate. From P5 this includes the per-exchange deadline: one pooled `RpcExchangeDeadline` per exchange, with no linked token per call |
| Events with no enabled sink | 0 (one field read and a mask test) |
| Events delivered to synchronous sinks | 0 from the library (`RpcEvent` is a `ref struct`) |
| `RpcChannelEventSink` (P6) | 0 after warm-up (pooled `RpcEventRecord`s) |
| HTTP send (P6) | `HttpRequestMessage` (single-use, F29), `HttpResponseMessage`, headers and the content object. The library owns and disposes the request message and content. Body bytes come from the pool (§14.1) and deadline CTSs follow the ingest design (§14.2). With a library-built handler, sends go through a plain `HttpMessageInvoker`, which avoids `HttpClient`'s per-request linked CTS. |
| Typed-data digest (P4) | 0 after warm-up. `encodeType` and `typeHash` are cached per document; encoded data is hashed from scratch buffers rented from the pool, charged to the budget and returned when the digest completes, never appended to the arena. `Keccak256` is one-shot (F38), so the scratch holds each struct's encoding. |
| WebSocket send and receive (P7) | 0 per message after connecting |

### 5.8 Memory bound

The library guarantees a bound on memory, not a default that suits every deployment. The memory one `RpcBufferPool` can hold is:

**Total = L + R<sub>small</sub> + R<sub>large</sub> + R<sub>tables</sub> + R<sub>states</sub> + T<sub>live</sub>**

| Part | Bound | Budgeted |
| --- | --- | --- |
| L: live rents | ≤ B = `MaxOutstandingBytes`. With B unlimited: ≤ Σ over concurrent request parses of P<sub>req</sub> + Σ over concurrent exchanges of E (from P5; E includes egress-held output, §5.9) + live `PooledBufferWriter` buffers outside an exchange + transport buffers (P6, P7) | Yes |
| R<sub>small</sub>: small-pool retention | Default pool: ≤ min(B, Σ over classes of class capacity × class length); figures below. Supplied pool: whatever that pool keeps | Capped by B, separately from L |
| R<sub>large</sub>: large-pool retention | ≤ `LargeBufferRetention` × Σ of the retained class lengths: 248 MiB at defaults | No |
| R<sub>tables</sub>: table retention | ≤ `TableRetentionLimit` (32 MiB), plus whatever `ArrayPool<T>.Shared` keeps of tables beyond it (trimmed by the runtime) | No |
| R<sub>states</sub>: per-state storage | (C + excess live states) × (25 KiB + D(d)), plus slot metadata. d is the deepest depth limit the state has walked. D(d) = 0 for d ≤ 64, else about 21 × d bytes: a 4-byte `int` and a 1-byte `bool` per level, plus a 16-byte frame per level beyond 8, so D(4,096) = 85,888 B (84 KiB). Slot metadata (pending): ≤ 128 B per slot of every padded exact pool (§5.3.1); 5,332 slots (20 of them in the large pool), about 0.65 MiB, at C = 64 with the Pending retention of §5.10.9 | No |
| T<sub>live</sub>: live side tables | Side tables of live envelopes not held by retention: ≤ live envelopes × T<sub>env</sub>. At request limits T<sub>env</sub> ≈ 7.2 KB in P1 and P2 (the 7,200-byte message table of a 100-message batch) and ≈ 107 KiB from P3 (plus the 102,400-byte field table: 100 messages × 64 fields × 16 B). Live envelopes are bounded only by the host's concurrency limits, not by C. From P5, every side-table array above `MaxRetainedTableBytes` is charged to B while rented (§5.4) and so counts in L | No; from P5, arrays above 128 KiB yes |

**Per-parse and per-exchange maxima** at default limits, B unlimited:
- **P<sub>req</sub>, P1 and P2: ≈ 28.3 MiB.** The payload takes 4 MiB, or 4.19 MiB once payloads are segmented (§5.10; n = 1 + ⌈(4,194,304 − 65,536) / 63,488⌉ = 67 payload chunks, 67 × 65,536 = 4,390,912 B). The arena holds up to 16 MiB (8 MiB reserved, rounded to powers of two). Duplicate-key storage holds ≈ 8.1 MiB including growth (§6.3).
- **P<sub>req</sub>, from P3: ≈ 36.2 MiB.** Map objects raise the structural duplicate-key bound to ≈ 15.7 MiB including growth, and `MaxDuplicateKeyStorageBytes` (16 MiB) caps it; the figure uses the cap: 4.19 + 16 + 16.
- **P<sub>resp</sub>, from P5: ≈ 98.1 MiB.** The payload takes 33.06 MiB in payload chunks (n = 1 + ⌈(33,554,432 − 65,536) / 63,488⌉ = 529, 529 × 65,536 = 34,668,544 B). The arena holds up to 32 MiB (16 MiB reserved). Duplicate-key storage is capped at 32 MiB. Side tables take ≈ 1.05 MiB (a 1,000-message response: the 1,024,000-byte field table, charged to B from P5, and the 72,000-byte message table, which is below 128 KiB and so not charged; counting it here is conservative).
- **E, from P5: ≈ 171 MiB per exchange**. P<sub>req</sub> (36.2) + the outbound body (≤ 4.1 MiB: 4 MiB, plus at most 18 extra bytes for each of 100 rewritten ids, plus 64 KiB of segment rounding) + one P<sub>resp</sub> (98.1; the merger keeps at most one upstream response live, §11.5) + merged output (≤ 32.1 MiB: `MaxExchangeResponseBytes` 32 MiB, plus 100 × (256 + 208) B of allowance and replacement entries, plus 64 KiB) = 170.5 MiB. `RpcOptions.MaxExchangeBytes` reports E for the options in use (§4.6).

**Defaults by host size** (B unlimited; R<sub>large</sub> 248 MiB, R<sub>tables</sub> 32 MiB, R<sub>states</sub> at 25 KiB per state; T<sub>live</sub> and slot metadata excluded):

| Logical processors | C | R<sub>small</sub> | Total | R<sub>small</sub> with the Pending retention | Total with the Pending retention |
| --- | --- | --- | --- | --- | --- |
| 16 | 64 | 136 MiB | L + 418 MiB | 260 MiB | L + 542 MiB |
| 64 | 256 | 520 MiB | L + 806 MiB | 632 MiB | L + 918 MiB |
| 128 | 512 | 1,032 MiB | L + 1,325 MiB | 1,128 MiB | L + 1,421 MiB |

R<sub>small</sub> is Σ over the classes 16 B to 1 MiB of max(C, min(4C, 4 MiB / length)) × length (§5.5.1). The Pending retention (§5.10.9) raises the 64 KiB class to 2,048 arrays: +124 MiB at C = 64, +112 MiB at C = 256 and +96 MiB at C = 512. Each total is R<sub>small</sub> + 248 + 32 + C × 25 KiB. Slot metadata adds about 0.65, 1.7 and 2.9 MiB at C = 64, 256 and 512 with the Pending retention.

**With a budget B** (default small pool): at most 2B + R<sub>large</sub> + R<sub>tables</sub> + R<sub>states</sub> + T<sub>live</sub>, plus any shared-pool table overflow. L and R<sub>small</sub> are each capped by B.

**Pinning.** Retention never shrinks, under memory pressure or otherwise. An adversary who drives the pool to its peak once (many concurrent maximum-size bodies, or slow bodies held to the deadline) keeps that retention pinned for the pool's lifetime. The bound above is the only guarantee. The §15.2 memory rows refer to this section.

**Sizing guidance.** `MaxOutstandingBytes` stays unlimited by default, because a correct default depends on the host's memory and concurrency. §5.11 gives the settings a firewall SHOULD use.
- A deployment that accepts untrusted traffic, such as a firewall, SHOULD set `MaxOutstandingBytes`, and SHOULD bound concurrent parses at the host (for example Kestrel's connection and request limits).
- Choose the largest B for which 2B + R<sub>large</sub> + R<sub>tables</sub> + R<sub>states</sub> + T<sub>live</sub> ≤ 75% of the process memory limit, with R<sub>states</sub> and T<sub>live</sub> sized for the host's concurrency limit on live envelopes. A refusal costs one request (`ResourceExhausted`, 503), never the process.
- Before P5, B ≥ N × P<sub>req</sub> (28 MiB before P3, 36 MiB from P3) never refuses N concurrent maximum-size request parses. From P5 the small-body reserve (§5.5.3) refuses large parses once outstanding bytes would pass 0.9 × B, so the rules become 0.9 × B ≥ N × 36.2 MiB (B ≥ N × 40.2 MiB) for request parses and 0.9 × B ≥ N × 171 MiB (B ≥ N × 190 MiB) for maximum-size exchanges. A lower B trades refusals of maximum-size bodies under load for memory.
- A request-only deployment MAY set `maxRetainedBufferBytes` to 8 MiB (the request `MaxArenaBytes`), which lowers R<sub>large</sub> to 4 × (2 + 4 + 8) = 56 MiB.
- Create one pool per process or listener (§5.5.5): every pool instance has its own retention.

**Worked example (firewall).** A 4 GiB process on 16 logical processors (C = 64), with the Pending retention (§5.10.9) and padded pools (§5.3.1), from P3, at request limits, with the host limiting live envelopes:
- Available: 0.75 × 4,096 = 3,072 MiB.
- Fixed terms: R<sub>large</sub> 248 MiB and R<sub>tables</sub> 32 MiB. R<sub>states</sub> includes 0.65 MiB of slot metadata.
- At most 64 live envelopes: R<sub>states</sub> = 64 × 25 KiB + 0.65 = 2.2 MiB; T<sub>live</sub> = 64 × 107 KiB = 6.7 MiB; the terms other than 2B total 288.9 MiB, so B ≤ (3,072 − 288.9) / 2 = 1,391.6 MiB.
- At most 1,000 live envelopes: R<sub>states</sub> = 1,000 × 25 KiB + 0.65 = 25.1 MiB (936 states beyond C, each holding its baseline); T<sub>live</sub> = 1,000 × 107 KiB = 104.5 MiB; the terms other than 2B total 409.6 MiB, so B ≤ (3,072 − 409.6) / 2 = 1,331.2 MiB.
- **B = 1.25 GiB (1,280 MiB) satisfies both**: 2 × 1,280 + 409.6 = 2,969.6 MiB ≤ 3,072 MiB.
- At that B the pool admits 35 maximum-size request parses before P5 (1,280 / 36.2 = 35.4). From P5 the small-body reserve leaves 0.9 × 1,280 = 1,152 MiB to large parses: 31 maximum-size request parses (1,152 / 36.2 = 31.8) or 6 maximum-size exchanges (1,152 / 171 = 6.7).

### 5.9 Host integration

- **After `PayloadTimeout`**: the library abandons the body read without draining it, so Kestrel logs error 67 ("body not drained"). Hosts SHOULD send the response, call `HttpResponse.CompleteAsync`, and then abort the connection (`HttpContext.Abort`). A timed-out body whose stream throws on cancellation raises one first-chance `OperationCanceledException` inside the library; it is caught and never crosses the API.
- **After `PayloadTooLong`**: the body carried more bytes than its `Content-Length` declared, which signals request smuggling or a desynchronised connection. The host MUST close the connection after sending the error response (or without one), and MUST NOT read another request from it (§15.3 rule 15).
- **After caller cancellation:** until the Pending caller-cancellation rule of §5.6 lands, a host that cancels the token of a stream that ignores cancellation waits for the deadline (§5.6).
- **Continuation context:** until the Pending completion-dispatch rule of §5.6 lands, a host MUST NOT hold a lock that its continuation of `ParseRequestAsync` also takes while it cancels the token it passed, because the continuation can run inside `Cancel()`.
- **Decoded bodies**: a host that decodes `Content-Encoding` passes `declaredLength: null` (§5.6).
- **Egress** (from P5). `PooledBufferWriter.DrainToAsync(Stream destination, CancellationToken ct)`, with an overload that also takes `minDataRateBytesPerSecond` and `gracePeriod`, writes the written segments to `destination` in order. The merger's drain mode passes the forward options' values (§11.5). It MUST increment the writer's version before it releases anything, return each segment to the pool once its write has completed, and leave the writer reset.
  - It enforces a minimum rate: `minDataRateBytesPerSecond` (default 16 KiB/s) after `gracePeriod` (default 5 s), by the average and sliding 2 s window rules of §5.6.
  - On a rate breach, a destination fault or caller cancellation it stops writing and returns every remaining segment exactly once.
  - It returns an `RpcDrainStatus` (Appendix F, P5): `Success`, `RateTooLow`, `DestinationFaulted` or `Cancelled`.
  - Held output decreases only as the destination accepts it. Until then it is live, budgeted bytes (L in §5.8).
  - Hosts SHOULD also set the server's own minimum response rate (Kestrel `MinResponseDataRate`; its default is 240 B/s after 5 s [U]) for untrusted clients.
- **Pool:** see §5.5.5, §5.8 and §5.11.

### 5.10 Segmented payloads (Pending)

This section is normative and **pending implementation**. It lands in several steps; each subsection applies from the landing of its own step (§0), and until then the "Today" text of §5.1 to §5.9 governs that concern. Once every step here has landed, this section governs payloads over 64 KiB, `GetPayload`, `Slice` and `PooledBufferWriter`. In this section "chunk k" means payload chunk k.

| Concern | Today | Pending |
| --- | --- | --- |
| Owned payload storage | One array, ≤ 1 MiB from the small pool, larger from the large pool | ≤ 64 KiB: one array (unchanged). Above 64 KiB: payload chunks from the small pool's 64 KiB class |
| Borrowed payload | One span | One span (unchanged) |
| `GetPayload()`, `Slice(JsonRange)` | `ROS<byte>` | `RpcByteSegments` (§5.10.5) |
| `GetMethodName`, `GetIdToken` | `ROS<byte>` | `ROS<byte>` (unchanged; guaranteed one span) |
| First stream rent | min(declared ?? `InitialBufferBytes`, `TrustDeclaredLengthUpTo`, limit) | min(declared ?? `InitialBufferBytes`, limit, 16 KiB) before the first data byte; `TrustDeclaredLengthUpTo` removed |
| Stream growth | Doubling with copies, up to the limit | Chunk 0 doubles up to 64 KiB; then a new chunk per 63,488 bytes, no copies |
| Quarantined read | Holds the whole buffer | Holds the in-flight payload chunk only |
| `MaxKeyBytes`, `MaxIdBytes`, `MaxMethodBytes` | ≥ 1, no maximum | Maxima 2,046, 2,048 and 341 |
| `PooledBufferWriter` | One array, doubling; `WrittenSpan` | Segments; `WrittenSegments`, `SliceWritten` |
| Tokeniser | One contiguous reader | The same reader for one span; a windowed reader for payload chunks, with identical results |

#### 5.10.1 Geometry

| Constant | Value | Why |
| --- | --- | --- |
| S, payload-chunk array | 65,536 | The largest power of two whose array stays under the 85,000-byte large-object threshold; an exact class of the small pool. |
| G, guard | 2,048 | Covers every value the walk must read as one span (§5.10.4). |
| O, owned bytes (stride) | S − G = 63,488 | The payload bytes each chunk owns. |

- **Threshold**: an owned payload of length L ≤ S is one array rented at the next power of two of L, as today. An owned payload with L > S is n = 1 + ⌈(L − S) / O⌉ payload chunks. Every borrowed payload is one span at any length.
- **Layout:** chunk k holds logical bytes [k·O, min(k·O + S, L)) at array index 0. Its window is window(k) = min(S, L − k·O). Every chunk but the last holds O owned bytes followed by a guard of G bytes; the last holds between G + 1 and S bytes and has no guard.
- **Mapping:** the only chunk-index function is index(x) = min(⌊x / O⌋, n − 1) for a logical offset x < L, clamped to the last chunk. ⌊x / O⌋ MUST be computed by a precomputed 64-bit reciprocal: q = (x × M) >> 64 with M = ⌈2⁶⁴ / O⌉, the product taken in 128 bits. M × O − 2⁶⁴ < O < 2¹⁶, so q is exact for every x < 2⁴⁸, far beyond the 2³⁰ offset limit; a test checks every boundary k·O ± 1 and 2³⁰ − 1. The geometry is unchanged: S stays an exact small-pool class; local(x) = x − index(x)·O < window(index(x)). A range (x, len) is contiguous exactly when local(x) + len ≤ window(index(x)). Every chunk lookup (resolution, the tokeniser's look-ahead, value iteration, segment enumeration, payload scans) MUST use this one clamped function; the unclamped form reads past the last chunk (a 191,993-byte whitespace request reproduces it).
- **Unchanged:** `JsonRange`, offsets, `PayloadLength`, the arena base (L) and every event field are logical. Nothing outside the store, the tokeniser, the payload scans, `GetPayload` and `Slice` can tell that a payload is chunked.
- **Array length independence:** a chunk's usable capacity is min(`array.Length`, S). Ingest MUST NOT write past S in any chunk, whatever length a supplied pool hands out.
- **Geometry object:** an internal `PayloadGeometry` (S, G) is a parameter of the pool, the store, ingest and the tokeniser. Production uses (65,536, 2,048). Tests MAY use smaller geometries (G ≥ 64 for the parser, G ≥ 6 for the tokeniser alone). It is never public. An internal geometry with S ≥ `MaxPayloadBytes` makes every payload single-chunk (the rollback lever), and the 16 KiB pre-data rent cap still applies.

#### 5.10.2 Store

- The payload chunk table is a side table on `EnvelopeState` (§5.4), a `PooledList<byte[]>` that clears every used slot before reuse or return (§5.5.4), kept within the table-retention rules. 529 references (a 32 MiB payload) take 4,232 B; the doubling list rents an 8 KiB array for them.
- A payload never sits partly in the table and partly elsewhere once attached: attachment validates every precondition (no payload attached, counts, lengths, table capacity) before it mutates anything.
- Release detaches each chunk (sets its slot to null) before returning it, attempts every return even if a supplied pool throws, and rethrows the first exception (§5.5.6). Full chunks return with a used length of S; the last returns with the bytes ingest handed out.
- Resolution never throws: it snapshots the table and count, reads each slot once, treats a null or short array as unresolvable, and computes in 64 bits. A torn snapshot under concurrent misuse gives `false` or bytes that the caller's generation check discards.

#### 5.10.3 Invariants

The implementation MUST maintain, and tests MUST assert, each of these.

| Id | Invariant |
| --- | --- |
| S1 | Chunk k's bytes [O, window(k)) equal chunk k + 1's bytes [0, window(k) − O). Guards are made from the library's own copy: each source byte is read from the caller's span, sequence or stream exactly once, and the overlap is produced by copying between the library's chunks, never by reading the caller's memory again. S1 therefore holds by construction in Release builds. |
| S2 | Every logical offset below L maps through index(x) to exactly one (k, local) with local < window(k). |
| S3 | Every range of at most G bytes inside the payload is contiguous. |
| S4 | Every reported offset is logical and equals the contiguous parse's. |
| S5 | Every payload chunk and writer segment returns exactly once, cleared or poisoned over the bytes ever handed out (for a writer segment, its full length once any span of it was handed out), and no table holds a reference to it afterwards. |
| S6 | `MaxPayloadBytes + MaxArenaBytes < 2³⁰` still bounds all offset arithmetic: at most 16,913 payload chunks at 2³⁰. |
| S7 | The parse result (statuses, offsets, every `RpcMessage` as raw bytes, fields, flags, events, and the bytes behind every range) is identical for every geometry, single-chunk included. |
| S8 | Payload memory is never exposed as `Memory<T>` or `ReadOnlySequence<T>` through the public API. |
| S9 | A value the walk needs as one span, and every range it exposes for later span access (an exposed id, a `Success` message's payload method range), is contiguous whenever options passed validation; otherwise the walk fails closed (§5.10.4). |
| S10 | Before the first data byte, a stream read holds at most 16 KiB, whatever the declared length and geometry. Afterwards it holds at most ⌈received / 63,488⌉ + 1 payload chunks of 64 KiB, plus the array chunk 0 is leaving while it grows: 16 KiB, or 32 KiB in the last doubling of a body without a declared length. For a 4 MiB body that is 67 chunks (4,390,912 B, within the bound of 68 and within 1.04 × 4,194,304 + 65,536 = 4,427,612 B). |

#### 5.10.4 Contiguity caps

The guard makes any run of at most G bytes that starts in a chunk's owned bytes contiguous. Three limits gain maxima derived from G, defined once in `PayloadGeometry`:

| Limit | Maximum | Why |
| --- | --- | --- |
| `MaxKeyBytes` | G − 2 = 2,046 | The quoted key token is then at most G |
| `MaxIdBytes` | G = 2,048 | The raw id token, quotes included |
| `MaxMethodBytes` | ⌊(G − 2) / 6⌋ = 341 | The fully escaped method (6 bytes per character) fits the guard |

Enforcement:
1. **Options validation:** `RpcParserLimits.IsValid` (both columns) and `RpcOptions.Builder.TryBuild` reject a value above its maximum; `TryBuild` also checks the configured pool's geometry (§4.6).
2. **Fail closed in the walk:** where options bypassed validation (an internal caller), a value the walk needs as one span that is not contiguous records the site's "too long" status (`KeyTooLong`, `IdTooLong` or `MethodTooLong`) at the value's offset and its bytes are never read; a range the walk would expose for later span access (an exposed id, a `Success` message's method range) that is not contiguous fails the same way and is not exposed.
3. **Test seam:** each fail-closed site increments an internal counter that tests assert. `Debug.Assert` is not used at these sites: on .NET 10 a failed assert terminates the test host.

The defaults (1,024, 128 and 128) are unchanged. A configuration valid today with a larger value fails validation once the Pending maxima land (migration note, §16.5).

#### 5.10.5 `RpcByteSegments`

```csharp
public readonly ref struct RpcByteSegments          // span-only: no Memory<T>, no ReadOnlySequence<T>
{
    public int Length { get; }
    public bool IsEmpty { get; }
    public bool IsSingleSegment { get; }
    public bool TryGetSpan(out ROS<byte> span);       // true when single-segment; generation-checked
    public bool TryCopyTo(Span<byte> destination);   // false, copying nothing, if destination is shorter than Length
    public Enumerator GetEnumerator();
    public ref struct Enumerator
    {
        public ROS<byte> Current { get; }
        public bool MoveNext();                       // resolves the next segment, then checks the generation
    }
}
```

- **Source:** only the library creates it, over an envelope (`GetPayload`, `Slice`) or a writer (`WrittenSegments`, `SliceWritten`); `default` is empty.
- **Segments** are owned-byte slices and never overlap. A range that fits one window, guard included, is one segment. An empty range yields no segments, `IsSingleSegment` true, and `TryGetSpan` true with an empty span.
- **`MoveNext`** MUST resolve the segment first and then check the generation (or the writer's version) with a full fence; a change throws `ObjectDisposedException`, so `Current` never exposes bytes resolved from a recycled state. A borrowed memory manager that fails throws `InvalidOperationException`.
- **`TryGetSpan`** resolves under the seqlock (check, resolve, check). For a multi-segment range it returns false; for a single-segment borrowed memory manager that fails it throws `InvalidOperationException`.
- **`TryCopyTo`** copies every segment, then checks the generation; on a change it clears `destination[..Length]` and throws `ObjectDisposedException`.
- **Lifetime** follows R6: a span is protected against sequential misuse only. The enumerator's per-step check catches use after `Dispose` between segments.
- **Not provided:** `ToArray`, `SequenceEqual`, `FirstSpan` and `Slice`. A consumer decision MUST NOT depend on `TryGetSpan` succeeding (§15.3 rule 14).

#### 5.10.6 Span and sequence ingest

- L ≤ S: unchanged (§5.6): one array rented and filled, then the state rented and the array attached.
- L > S: the state is rented **first**; then each chunk is rented and appended to the state's table; the source is copied into the owned bytes once, and each guard is filled from the next chunk's library copy (S1). A sequence is read with a `SequenceReader<byte>` in one forward pass (linear in segments plus chunks, no allocation).
- **Failure part-way:** a budget refusal at any chunk gives `ResourceExhausted` with a `default` envelope; recycling the state returns every chunk already rented, exactly once, and `OutstandingBytes` returns to its value before the call. A supplied pool that throws on a chunk rent has the same cleanup, and the exception propagates (§5.5.6).

#### 5.10.7 Stream ingest

- **First rent**: until the first data byte arrives, a stream read holds at most 16 KiB (`PreDataRentCapBytes`, internal, 16,384). The first rent is min(declared ?? `InitialBufferBytes`, limit, 16 KiB). `TrustDeclaredLengthUpTo` is removed; `InitialBufferBytes` keeps its validation (≥ 1) and values above 16,384 are clamped for the first rent. Every body above 16 KiB with a declared length pays one extra rent and one copy of 16 KiB; payloads of at most 16 KiB are unchanged.
- **Chunk 0** grows by doubling with a copy, up to S: each growth rents min(max(2 × capacity, declared ?? 0), S, limit), so a declared body reaches its size in one copy of at most 16 KiB.
- **Further chunks:** when the current chunk holds S bytes and the probe byte arrives below the limit, chunk k + 1 is opened. Order (no path may leave one array both in the read's buffer and in the table):
  1. append chunk k to the table; if that fails, chunk k stays the read's buffer and the read gives `ResourceExhausted`;
  2. rent chunk k + 1 into a local; on refusal, `ResourceExhausted` (chunk k is in the table, so recycling returns it);
  3. only then make chunk k + 1 the read's buffer, copy chunk k's [O, S) into its [0, G), store the probe byte at G and continue at G + 1.

  No chunk is opened before the probe byte arrives, so a body that ends exactly at a chunk boundary rents nothing extra.
- **Limits:** outcomes (`PayloadEmpty`, `PayloadTruncated`, `PayloadTooLong`, `PayloadTooLarge`, `PayloadTimeout`, `PayloadAborted`) and the time limits are decided exactly as in §5.6, on logical byte counts. A declared length affects only the early `PayloadTooLarge` refusal, `PayloadTooLong`, `PayloadTruncated`, chunk 0's growth and the size of the last chunk; a false `Content-Length` costs at most one 16 KiB rent until data arrives, for at most `DataRateGracePeriod`.
- **Quarantine:** when a read is abandoned, the thread that wins the abandon decision detaches the completed chunks under the operation's gate. Under the Pending dispatch rule of §5.6 the abandon completion runs on the operation's cached thread-pool work item, and that work item, not the thread that won the decision, returns the detached chunks: **outside** the gate and before it completes the call, each `Return` in its own exception handler, so a throwing supplied pool cannot stop the other returns. A fault is recorded in a test seam and dropped, never thrown from the work item, a timer callback or the read loop. The chunk the pending read targets stays the read's buffer and is released by the late completion or the finaliser, exactly once. A quarantined read therefore holds at most one 64 KiB chunk.

#### 5.10.8 Segmented `PooledBufferWriter`

- Segment 0 starts at 256 bytes and grows by doubling with a copy up to S. After that the writer appends S-byte writer segments from the small pool; nothing is copied. Writer segments have no guard.
- `GetSpan(sizeHint)` / `GetMemory(sizeHint)` with sizeHint > S seals the current segment and appends one **oversize segment** of the next power of two (the small pool up to 1 MiB, the large pool above). This is the only way the writer reaches the large pool.
- **Clearing**: `Reset` and `Dispose` clear every handed-out byte of every segment, the unused tail of any segment of which a span was handed out included (§5.5.4).
- The writer's total stays at most 1 GiB: a request past it throws `InsufficientMemoryException` (internal `TryGetSpan` returns false) and leaves the writer unchanged.
- A budget refusal at a segment opening behaves as today: `GetSpan` and `GetMemory` throw `InsufficientMemoryException`, the library's writers return `ResourceExhausted`, and the writer is unchanged.
- `WrittenSpan` is removed. `WrittenSegments` returns all written bytes and `SliceWritten(int offset, int length)` a sub-range, both as `RpcByteSegments` checked against the writer's version on every step.
- `Reset`, `Dispose`, the finaliser and segment-0 regrowth MUST increment the version with a full fence **before** detaching or returning any segment. `Reset` keeps segment 0 if it is at most S bytes and returns every other segment. `Dispose` and the finaliser return every segment exactly once. The segment table is cleared of references on `Reset` and `Dispose`.
- An outbound body that takes the writer's segments owns them until the send completes (§14.1); the caller cannot `Reset` or reuse the writer meanwhile.

#### 5.10.9 Retention

- `RpcBufferPool` gains `payloadChunkRetentionBytes` (default 134,217,728 = 128 MiB, range 0 to 2,097,151 × 65,536) and `PayloadChunkRetentionBytes`. The 64 KiB class keeps max(its class capacity, min(`payloadChunkRetentionBytes` / 65,536, 2,097,151)) arrays: 2,048 at the default, enough for three concurrent 32 MiB responses or 30 concurrent 4 MiB requests. `ArgumentOutOfRangeException` outside the range.
- `MaxOutstandingBytes`, when set, still caps total small-pool retention.
- A supplied `smallPool` serves payload chunks itself; the parameter then has no effect.
- Retention follows the peak and is never trimmed (§5.8). Misses past it allocate 64 KiB small-object-heap arrays, which the collector reclaims.
- The large pool's `maxRetainedBufferBytes` default stays 32 MiB until the segmented writer lands; it is then reviewed against measured evidence.
- At the same stage it is decided whether the small-pool classes above 64 KiB keep fewer than C arrays (§5.5.1).

#### 5.10.10 Tokeniser and walk

- Payload chunks are read by a windowed tokeniser under a walk generic over the token reader. Its tokens, offsets, depths, errors and `BytesConsumed` MUST equal the contiguous tokeniser's for every input and every split (S4, S7).
- UTF-8 is validated piecewise: piece k ends at the stride end O of chunk k, moved forward past at most 4 continuation bytes into the guard. The body is valid exactly when every piece is valid, and the first invalid offset equals the whole-body scan's.
- One source generic over a mode, or two tokenisers with the differential suite as the drift guard, is decided by a quiet-machine benchmark.
- From P3, every grammar or decoder that may meet a value longer than G takes the value in either form (one span, or windows of a chunked payload) and decodes into the arena (§6.1).

#### 5.10.11 Memory an adversary can pin

| Attack | Today | Pending |
| --- | --- | --- |
| Slow body | Holds the next power of two of the bytes received | Holds the bytes received, rounded up to 64 KiB, within the data-rate window rules of §5.6 |
| Bodies just past a power of two (2 MiB + 1) | Each rents 4 MiB | Each rents its size plus about 3% |
| A stream that ignores cancellation | Pins the whole buffer | Pins one 64 KiB payload chunk |
| Driving pool retention to its peak | Ratchets the large pool to 248 MiB | Ratchets the 64 KiB class to `payloadChunkRetentionBytes`, once |
| Many concurrent large bodies | Bounded only by `MaxOutstandingBytes` | The same; charges are exact per chunk |
| Header-only requests (HTTP/2 streams whose body never starts) | 64 KiB budgeted per pending read until the grace period ends: at 40 B per HEADERS frame, filling 1 GiB takes 16,384 pending reads, 8,192 streams/s, about 2.6 Mbit/s | Pending: 16 KiB per pending read, so 65,536 pending reads, 32,768 streams/s, about 10.5 Mbit/s (4 times the cost), and at 100 streams per connection 656 connections, which host limits bound (§5.11) |

### 5.11 Firewall profile

The settings below are SHOULD values for a firewall or any host that accepts untrusted traffic. Library defaults are unchanged. A short version for the rows that apply to 0.1.0 belongs in the package README (Pending).

| Setting | Library default | Firewall profile (SHOULD) | Why |
| --- | --- | --- | --- |
| `MaxOutstandingBytes` (B) | Unlimited | The largest B with 2B + R<sub>large</sub> + R<sub>tables</sub> + R<sub>states</sub> + T<sub>live</sub> ≤ 75% of the process memory limit, with R<sub>states</sub> and T<sub>live</sub> sized for, and enforced by, the host's limit on concurrent requests (live envelopes). For 4 GiB, 16 logical processors, with the Pending retention (§5.10.9), from P3, ≤ 1,000 live envelopes: B ≤ 1,331 MiB, so B = 1.25 GiB (worked example, §5.8) | §5.8 |
| `maxRetainedBufferBytes` | 32 MiB | 8 MiB for request-only hosts (R<sub>large</sub> 56 MiB) | §5.8 |
| Small-pool retention | Per §5.5.1 | Per §5.5.1 until the decision on classes above 64 KiB is taken | §5.5.1 |
| `MaxReadDuration` | 30 s | 10 s | Shorter pinning by slow bodies |
| `MinDataRateBytesPerSecond`, `DataRateGracePeriod` | 4 KiB/s, 2 s | Unchanged | §5.6 |
| Event levels | Catalogue (§13.4) | 2001 demoted to `Debug` until P2: in 0.1.0 the registry is empty, so 2001 fires for every `Success` message (§13.4). Audit records come from statuses and flags, never from events (§13.3) | Events are diagnostics |
| Host: Kestrel `MaxConcurrentConnections`, HTTP/2 `MaxStreamsPerConnection` | Host's (100 HTTP/2 streams per connection [U]) | Bounded so that concurrent streams × (16 KiB, or 64 KiB until the Pending pre-data cap of §5.10.7 lands, + 25 KiB) fits in about 5% of B: the pre-data rent and 25 KiB of state per stream | §5.10.11 |
| Host: `MaxRequestBodySize` | Host's | `Request.Limits.MaxPayloadBytes` | |
| Host: `MinResponseDataRate`, `MaxResponseBufferSize` | 240 B/s after 5 s, 64 KiB [U] | 16 KiB/s after 5 s; 64 KiB | Slow egress (§5.9) |
| Host: per-tenant concurrency | None | A per-tenant in-flight request limit before parsing | Fairness (§5.5.3) |
| From P5: `RpcBudgetScope` | None | One per tenant, at the default max(B / 16, E) or more | §5.5.3 |
| From P5: exchange limits | §14.5 | §14.5 defaults; `MaxUndrainedOutputBytes` 1 MiB; drain minimum rate 16 KiB/s after 5 s | §14.5 |
| From P7: server `MaxMessageBytes`, `MaxOutboundQueueBytes` | 4 MiB, 4 MiB | 1 MiB each, for relays without large responses | §14.5 |

## 6. Request parsing

### 6.1 Pipeline

```mermaid
flowchart TD
  A[Ingest] --> L[Payload limit] --> E0{empty, whitespace-only or BOM-only?}
  E0 -- yes --> PE[PayloadEmpty]
  E0 -- no --> B[BOM strip/reject] --> C[Utf8.IsValid] --> D[Envelope walk]
  D --> E{root}
  E -- object --> M[Message walk] --> T1[Trailing-content scan] --> V[Message status, events]
  E -- array --> BA["Batch walk: each item → Message walk, BatchTooLarge at the separator after item MaxBatchItems, EmptyBatch"] --> T2[Trailing-content scan] --> BV["Batch checks: duplicate ids, mixing, InvalidItem"] --> V
  E -- other --> X[InvalidRoot]
  M --> P{params before method?}
  P -- yes --> R[Deferred: new tokeniser over the params range]
```

This order is normative: the empty-body check runs before the BOM rule, and the trailing-content scan runs before the batch checks.

- **Tokeniser.** Every read site uses the library's internal non-throwing RFC 8259 tokeniser (R1): the envelope walk, deferred `params`, nested typed data (P4) and response views (P5). It reads one contiguous span, validates every byte it passes over, and never throws or allocates. It does not validate UTF-8, so the `Utf8.IsValid` pass (I1, F1) runs first. The rule is an outcome, not a mechanism: the UTF-8 result MUST equal a whole-body `Utf8.IsValid` before the walk (I1, §6.8), including the first invalid offset. R-F MAY fuse the check into the tokeniser, gated by the differential corpus; The piecewise validation of payload chunks (§5.10.10) stays. Its depth and offset semantics match `Utf8JsonReader` (F31), which lets the tests compare the two token by token (§17.1). **Pending:** a windowed reader reads payload chunks with identical results (§5.10.10).
- **Manual walk only.** The tokeniser has no skip operation (F31 shows why `Utf8JsonReader.Skip()` would be unsafe). Every value, including unknown members, opaque params and unviewed results, is walked token by token, so every container inside a message object passes the depth check and the duplicate check. Inside a non-object batch item only the tokeniser's checks (syntax, depth) run; `NotAnObject` (1) outranks every member status, so no member check could change the outcome.
- **Depth:**
  - The root container has depth 0 (F31). The tokeniser enforces `MaxDepth` absolutely, bias included, and reports `DepthExceeded` without an exception; there is no second check in the walk.
  - Depths 0 to 63 use an inline word. Deeper limits use per-reader depth stacks in the state's walk scratch, allocated on the first walk that needs them and reallocated only when a later walk needs a deeper stack, so a warm state's depth never allocates. `Utf8JsonReader` allocated above depth 64 (F6); the tokeniser does not.
- **Response depth** (P5):
  - The response tokeniser's limit is the maximum `RpcResultSchema.MaxDepth` over all methods the expectation lists, capped by `RpcParserLimits.EffectiveDepthCeiling` (§6.2).
  - The walk records the deepest level inside each message's `result`.
  - After correlation, a message deeper than its own method's limit gets `NestedLimitExceeded`. The `id` can follow the `result`, so the per-message check cannot run earlier.
- **Sub-range tokenisers** (deferred `params`, nested typed-data documents, enumerators, views) add a base offset to every reported offset, and a depth bias to every depth check (F31).
- **Deferred extraction:** when `params` precedes `method`, a second tokeniser runs over the `params` range only.
- **Duplicates at every depth:**
  - In requests, exact duplicate member names (after unescaping) are rejected in **every** object of a message, including opaque regions (I5).
  - Fold-equal duplicates are rejected in validated objects (I7). In opaque regions they set the flag `OpaqueFoldDuplicate` in every profile (part of `InspectionIncomplete`). `Strict` also rejects the message with status `DuplicateKey`, because Appendix F has no `OpaqueFoldDuplicate` status. Go would resolve `{"tracer":"callTracer","Tracer":"…"}` last-wins.
- **Malformed JSON:** the tokeniser reports the first offending byte, which becomes `InvalidJson` with the absolute offset. No exception path exists on input (G5).
- **Long values** (from P3): every grammar, decoder or copier that may meet a value longer than G (§5.10.4) MUST accept it as one span or as windows of a chunked payload, and decode into the arena; raw copies (forward builder, merger, canonicaliser, redactor) copy segment by segment.
- **Events:** the parser emits events at the end, never per token (§13.4).

### 6.2 Limits (`RpcParserLimits`)

`RpcParserLimits` is a `readonly record struct` with `Default` (the request column), `ResponseDefault` (the response column) and `IsValid`; `default(RpcParserLimits)` is invalid. Requests and responses use separate instances. "From" says when the parser first enforces a limit; every limit is validated from P1.

| Limit | Request | Response | From | Notes |
| --- | --- | --- | --- | --- |
| `MaxPayloadBytes` | 4 MiB | 32 MiB | P1 | A six-blob network-form transaction is about 1.6 MiB in hex |
| `MaxArenaBytes` | 8 MiB | 16 MiB | P1 | Reserved arena capacity (§5.2) |
| `MaxDepth` | 32 | 64 | P1 | At most 4,096. A limit above 64 uses per-reader depth stacks (§6.1). |
| `MaxDepthCeiling` | 32 (unused) | 4,096 | P5 | At most 4,096. The upper bound for schema-raised response depth. `EffectiveDepthCeiling` = max(`MaxDepth`, `MaxDepthCeiling`), so raising `MaxDepth` alone is valid. |
| `MaxBatchItems` | 100 | 1,000 | P1 | `BatchTooLarge` is decided at the separator after item `MaxBatchItems`, even if the next item is malformed or the separator is a trailing comma; the reply is -32005, not -32700. The walk does not tokenise the bytes after that separator. The whole-body UTF-8 check (I1) runs before the walk, so invalid UTF-8 anywhere in the body still gives `InvalidUtf8` (§6.1, §6.8). The response limit MUST be at least the request limit (`TryBuild` checks it) and SHOULD be at least the largest batch the consumer sends (geth's own limit is 1,000, F15). |
| `MaxMembersPerObject` | 64 | 65,536 | P1 | All members count, in every object (including opaque regions, because every object is checked for duplicates). Exceeding it gives `TooManyMembers`. Responses are large (`txpool_content`, prestate traces), so the response limit stays 65,536: a 65,536-member prestate object is legitimate, and `MaxDuplicateKeyStorageBytes` bounds the memory. |
| `MaxDuplicateKeyStorageBytes` | 16 MiB | 32 MiB | P3 (request), P5 (response) | Every charged byte of the parse's duplicate-key storage at any instant, both arrays of a growth included (§6.3). Exceeding it gives `ArenaExhausted`. A new member, added before the first publish. |
| `MaxMapEntries` | 1,024 | 1,024 | P3 | Address- or slot-keyed maps (state overrides, `state`, `stateDiff`, storage-values requests). These are checked against this limit instead of `MaxMembersPerObject`. Exceeding it gives `NestedLimitExceeded`. |
| `MaxNestedDocuments` | 8 | 8 | P4 | Nested typed-data documents per payload. |
| `MaxInjectedJsonBytes` | 1 MiB | 1 MiB | P5 | JSON supplied through dispositions and response actions (§7.2) |
| `MaxIdBytes` | 128 | 128 | P1 | Raw token length, including the quotes of a string id. **Pending:** at most 2,048. |
| `MaxMethodBytes` | 128 | 128 | P1 | After unescaping. On responses it applies to server notifications. **Pending:** at most 341. |
| `MaxParams` | 16 | 16 | P1 | Hard cap on params array elements for any method. Exceeding it gives `ParamsLimitExceeded`. |
| `MaxFieldsPerMessage` | 64 | 64 | P3 | Exceeding it gives `TooManyFields`. |
| `MaxKeyBytes` | 1,024 | 1,024 | P1 | Raw key length. Exceeding it gives `KeyTooLong`. **Pending:** at most 2,046. |

The response column is read only from P5, except `MaxPayloadBytes`, `MaxArenaBytes` and `MaxBatchItems`, which `TryBuild` reads.

**Validation** (`IsValid`, and `TryBuild` for every option path):
- `MaxPayloadBytes`, `MaxDepth`, `MaxDepthCeiling`, `MaxBatchItems`, `MaxMembersPerObject`, `MaxIdBytes`, `MaxMethodBytes` and `MaxKeyBytes` are at least 1; `MaxArenaBytes`, `MaxDuplicateKeyStorageBytes`, `MaxMapEntries`, `MaxNestedDocuments`, `MaxInjectedJsonBytes`, `MaxParams` and `MaxFieldsPerMessage` are at least 0;
- `MaxDepth` and `MaxDepthCeiling` are at most 4,096;
- `MaxPayloadBytes + MaxArenaBytes` is below 2³⁰, summed in `long`;
- **Pending:** the three maxima above.

`EvmLimits` (defaults; enforced from P3):

| Limit | Default |
| --- | --- |
| `MaxAccessListEntries` | 1,024 |
| `MaxStorageKeysPerEntry` | 1,024 |
| `MaxAuthorizations` | 256 |
| `MaxBlobs` | 6 (EIP-7594 per-transaction cap, F37) |
| `MaxFilterAddresses` | 1,000 |
| `MaxTopicAlternatives` | 1,000 (geth's cap, F27) |
| `MaxSimulateBlocks` | 16 (geth allows 256, F33) |
| `MaxSimulateCallsPerBlock` | 256 (geth allows 5,000) |
| `MaxSimulateCallsTotal` | 1,024 (geth allows 10,000) |
| `MaxAuthorizationsPerSimulateCall` | 64 |
| `MaxWithdrawals` | 16 |
| `MaxTraceTimeout` | 5 s (geth's default; above it a trace config is flagged `TraceTimeoutOverride`, §9.4). Added in P3; `EvmLimits` does not have it yet. |
| `MaxSignatureRecoveriesPerPayload` | 512. Counted per envelope by `TryGetSender` and `EvmAuthorizationHost`; a cached result does not count. 512 ≥ `MaxAuthorizations` + 1 (257, one maximal type-4 transaction) and covers a 100-transaction batch with up to 412 authorisations in total (4.12 each). A consumer that raises `MaxAuthorizations` or `MaxBatchItems` SHOULD raise it to at least `MaxAuthorizations` + `MaxBatchItems`. |
| `MaxStorageSlotsTotal` | 1,024 slots across one `eth_getStorageValues` request, mirroring geth's `maxGetStorageSlots` (F42) |
| `MaxOverrideSlotsTotal` | 4,096 `state` and `stateDiff` slots across all state overrides of one message (no geth counterpart) |

Exceeding `MaxSignatureRecoveriesPerPayload` gives `RpcFactStatus.LimitExceeded` (Appendix F, P3) on the fact that needed the recovery. Exceeding any other limit except `MaxTraceTimeout` gives `NestedLimitExceeded`. A trace timeout above `MaxTraceTimeout` is not an error: it sets the flag `TraceTimeoutOverride` (§9.4).

There is no token budget. The walk does constant work per byte. The super-linear parts are bounded: unescaping by `MaxKeyBytes`; duplicate detection by `MaxMembersPerObject`, `MaxDuplicateKeyStorageBytes` and the probe-chain cap (§6.3); map de-duplication by `MaxMapEntries` and a hashed, expected-linear check (§6.3).

### 6.3 Strings, keys and folding

- **`JsonUnescaper`** is non-throwing. It writes into the arena or into per-state scratch. A lone or mis-ordered surrogate gives `InvalidEscape`. It never substitutes U+FFFD.
- **`JsonKeyMatcher`:**
  1. Unescaped keys: a length-checked loop of `SequenceEqual` comparisons against `static ROS<byte>` literals.
  2. Escaped keys: if the raw length exceeds 6 × (the longest known key in the table) + 12, the key cannot be known. Otherwise unescape it into the state's 256-byte key scratch and match.
  3. On a miss, run `GoFold.Equals` against the table: ASCII letters fold, `C5 BF` ≡ `s` and `E2 84 AA` ≡ `k`. This set is complete (F9), so a bounded byte loop with no Unicode tables suffices.
  4. **Pending:** the matcher MUST check the raw length bound before it reads any byte of the key. Today it scans the key for a backslash first; behaviour is unchanged by the reorder, because no key longer than the bound can match.
- **Duplicate detection**:
  - **Storage:** every key that reaches the duplicate check is unescaped and Go-folded into duplicate-key storage owned by the state's walk scratch, not the arena. A key that already failed with `KeyTooLong` or `TooManyMembers` is not stored.
  - **Per depth:** depths 0 to 7 each have a set with an unbudgeted 2,944-byte baseline. Deeper objects share one set as a stack of frames. Growth beyond a baseline, and all deep storage, is rented from the buffer pool and charged to the budget; a refusal gives `ArenaExhausted`. Growth arrays are returned when their object closes; only the baselines persist, zeroed after each object.
  - **Lookup**: up to 8 stored keys are compared linearly. Beyond that:
    - in an object whose member limit is at most 64, a `System.HashCode` index of the folded form (randomly seeded per process) is used: at most 2,016 comparisons per object even under collisions;
    - in an object whose member limit exceeds 64 (request map objects from P3; every response object from P5), the index hashes with Marvin, the BCL's keyed 32-bit hash: `string.GetHashCode(ReadOnlySpan<char>)` over the folded bytes reinterpreted as `char`, with an odd tail byte appended. A probe chain longer than 64 fails closed with `TooManyMembers` (request map objects: `NestedLimitExceeded`).

    The BCL has no keyed 64-bit hash, and `System.IO.Hashing` would add a package. Every hit is confirmed by comparing the bytes. An unescaped key MAY be identified by its payload range instead of being copied, with hits confirmed by `GoFold.Equals` on the raw keys; only escaped keys must then be copied.
  - **Bound**: live storage holds the exact and folded form of each key of the currently open objects, plus about 28 bytes per key. Its structural bound is the sum, over the objects open along the deepest path, of (that object's member limit × (2 × `MaxKeyBytes` + 28)). The member limit is `MaxMapEntries` for map objects (from P3) and `MaxMembersPerObject` otherwise. Storage is twice that while a growth holds both arrays. `MaxArenaBytes` does not count it.
  - **Cap:** storage is also capped by `RpcParserLimits.MaxDuplicateKeyStorageBytes` (request 16 MiB, enforced from P3; response 32 MiB, from P5). The cap counts every charged byte of the parse's duplicate-key storage at any instant, both arrays of a growth included. Passing it gives `ArenaExhausted`.
  - **Bounds by phase:**
    - P1 and P2, request limits: the structural bound governs: 32 × 64 × (2,048 + 28) = 4,251,648 B ≈ 4.05 MiB (≈ 8.1 MiB during growth).
    - From P3, request limits: the deepest path holds two nested maps (state-override address → `stateDiff`): 2 × 1,024 × 2,076 + 30 × 64 × 2,076 = 8,237,568 B ≈ 7.86 MiB (≈ 15.7 MiB during growth), under the 16 MiB cap.
    - Response limits: the structural bound is 64 × 65,536 × (2,048 + 28) B ≈ 8.1 GiB, so the 32 MiB cap governs. A legitimate maximal response object, 65,536 keys of 66 bytes, takes 65,536 × (2 × 66 + 28) B = 10 MiB (20 MiB during growth).
  - **Map keys** (addresses, slots; P3) are decoded to their 20 or 32 bytes and de-duplicated by value in a seeded hash table, with every hit confirmed by comparing the bytes: expected O(n), never pairwise comparison. A 1,024-key map costs 1,024 inserts, against 523,776 pairwise comparisons.
  - No `stackalloc` is used inside the iterative walk.
- **Non-ASCII keys:** any byte ≥ 0x80, or any escape of a code point ≥ U+0080, in an envelope key gives `NonAsciiKey` in every profile, except that the `Geth` dialect accepts the Go fold runes `ſ` and `K` (raw or escaped) and treats them as fold variants. Other parsers fold more than Go does (Java folds `ı` and `İ`, .NET `OrdinalIgnoreCase` folds Kelvin). From P3 the same rule applies to the keys of validated objects.
- **Method names** are exact bytes after unescaping, with no Unicode normalisation. A byte outside 0x21 to 0x7E gives `MethodNotAscii` in `Strict` and is flagged otherwise. Registry names are ASCII, so such a method can never match.

### 6.4 Invariants (all profiles; dialects as stated)

| # | Invariant | Status |
| --- | --- | --- |
| I1 | Valid UTF-8 | `InvalidUtf8` |
| I2 | RFC 8259 JSON | `InvalidJson` |
| I3 | Only whitespace after the root | `TrailingContent` |
| I4 | Every limit (§6.2) | Per limit |
| I5 | No two members of **any** object in a request message are equal after unescaping (in responses, from P5: envelope members in every profile, other objects in `Strict`) | `DuplicateMember` (message object), `DuplicateKey` (any other object) |
| I6 | No message member name folds to `jsonrpc`, `id`, `method`, `params`, `result` or `error` without being identical to it | `FoldedMemberName` |
| I7 | Within any object the parser validates, no two keys fold to the same known key, and no two map keys decode to the same value (P3) | `DuplicateKey` |
| I8 | No invalid escape in member names or in any string the library interprets | `InvalidEscape` |
| I9 | `method` is a non-empty string: `"method":""` gives `InvalidMethod` in every profile, as geth rejects it. `id` is a string, number or `null`. | `InvalidMethod`, `InvalidId` |
| I10 | A batch does not mix requests or notifications with responses or server notifications. `MixedBatch` needs both a request-shaped item (a `method`, and neither `result` nor `error`) and a response-shaped item (a `result` or `error`); a batch of response-shaped items only is not mixed (§6.7). | `MixedBatch` |
| I11 | EVM: when `data` and `input` are both non-null, their decoded bytes are equal (stricter than geth, F14; P3) | `InputDataMismatch` |
| I12 | A request-direction message has a `method` and carries neither `result` nor `error`. geth would treat `method` + `id` + `result` as a call (F10). | `ForbiddenMember` |
| I13 | Envelope keys (and, from P3, keys of validated objects) are ASCII, except that the `Geth` dialect also accepts the Go fold runes `ſ` (C5 BF) and `K` (E2 84 AA), raw or escaped (§6.3) | `NonAsciiKey` |

Dialects never relax I1 to I12; I13 is the one invariant a dialect qualifies, and only by the fold runes of F9.

### 6.5 Profiles

`RpcProfile.Strict` (the default), `Compatible` and `Permissive` are presets. The "Option" column names the `RpcProfile` property that overrides a row; a phase in brackets means the row becomes an option in that phase and is fixed by its preset until then. The notification row is fixed.

| Row | Option | Strict | Compatible | Permissive |
| --- | --- | --- | --- | --- |
| Leading BOM | `AllowLeadingBom` | reject | strip (envelope flag) | strip |
| `jsonrpc` missing (geth rejects it, F10) | `AllowMissingJsonRpc` | reject | allow, flag | allow, flag |
| `jsonrpc` ≠ `"2.0"` | `AllowNonStandardJsonRpc` | reject | reject | allow, flag |
| Unknown envelope member | `AllowUnknownEnvelopeMembers` | reject | ignore, flag | ignore, flag |
| Escaped method | `AllowEscapedMethod` | reject | unescape, flag | unescape, flag |
| Method folds to a registered name | (P2) | reject | no match, flag | no match, flag |
| Method not printable ASCII | `AllowNonAsciiMethod` | reject | flag | flag |
| `params: null` | `AllowNullParams` | reject (`InvalidParamsShape`) | absent for extraction (as in geth); the message reports `ParamsShape = Null`, `ValueKind = Params` and flags `ParamsNull` | same |
| `params` is a scalar | `AllowScalarParams` | reject | reject | allow, no extraction, flag |
| `params` is an object for a positional-only protocol, such as EVM (it depends only on the protocol, so it applies from P1) | `AllowObjectParams` | reject (`InvalidParamsShape`) | no extraction, flag `ParamsNotExtracted` | same |
| Fewer params than required | (P3) | reject | reject | flag |
| More params than declared (within `MaxParams`) | (P3) | reject | flag | allow, flag |
| Unknown key in a validated object | (P3) | reject | allow, flag | allow, flag |
| Single folded key in a validated object (`"To"`) | (P3) | reject | accept as canonical, flag | same |
| Escaped string in a validated value | (P3) | reject | unescape, flag | unescape, flag |
| Grammar failure (§9.6) | (P3) | reject | reject | flag, fact `Invalid` |
| Typed-data JSON number above 2⁵³−1 for an integer type | (P4) | reject | flag | flag |
| Non-object or `null` batch item | `IsolateNonObjectBatchItems` | reject payload | item `NotAnObject` | same |
| Object batch item that fails any message check (§6.8) | `IsolateFailingBatchItems` | reject payload (`InvalidItem`) | isolate: the failure stays on the item | same |
| Duplicate ids in a batch | `AllowDuplicateBatchIds` | reject | flag | flag |
| Fold-equal duplicate keys in an opaque region (§6.1; the flag `OpaqueFoldDuplicate` is set in every profile) | `AllowOpaqueFoldDuplicates` | reject (`DuplicateKey`) | allow, flag | allow, flag |
| Notification (fixed; consumers block notifications with dispositions, §11.3) | none | allow, flag | allow, flag | allow, flag |
| `id: null` | `AllowNullId` | reject | allow, flag | allow, flag |
| Numeric id with a fraction or exponent | `AllowNonIntegralId` | reject | allow, flag | allow, flag |
| `0X` prefix (F12) | (P3) | reject | allow, flag | allow, flag |

**Forwarding safety of tolerated deviations**. In `Compatible` or `Permissive`, every tolerated deviation inside a message that stays `Success` either cannot make a node act on anything the library did not inspect, or sets a flag in `RawForwardingUnsafe` or `InspectionIncomplete`. A node may still reject such a message: for example, geth rejects a missing `jsonrpc` (F10), which sets only `JsonRpcMissing`. The node behaviour of `MethodEscaped`, `EscapedValue` and `IdNull` outside geth is unverified [U]. **Pending:** until it is verified, `MethodEscaped` and `EscapedValue` are in `RawForwardingUnsafe(Unknown)`, so under the `Unknown` dialect a message with an escaped method or an escaped validated value is unsafe to forward raw (rule 3). `Geth` relaxes both: geth unescapes the method (F43) and its hex decoders reject escaped values (§11.6). Today neither flag is in the set. **Isolated failed batch items** (`IsolateNonObjectBatchItems`, `IsolateFailingBatchItems`) set no flag on the messages that succeed: a Compatible batch whose second item has a duplicate `method` parses with payload status `Success` and no flag on any surviving message. A payload that holds a failed item is therefore **never** safe to forward raw: raw forwarding requires `AllMessagesSucceeded` (§15.3 rule 2). Canonical forwarding (§11.6, from P5) removes the difference.

### 6.6 Dialects

A dialect changes two things: which non-ASCII key bytes the parser accepts (I13), and which flags are safe for **raw** forwarding. Canonical forwarding rewrites keys to their exact spelling, so the node always receives what the library interpreted.

| `RpcDialect` | Effect on raw forwarding of messages flagged `KeyFoldVariant`, `UnknownKeys`, `MethodEscaped` or `EscapedValue` |
| --- | --- |
| `Unknown` (default) | Unsafe: the flags stay in `RawForwardingUnsafe` (`MethodEscaped` and `EscapedValue` pending, as described under forwarding safety above). Non-ASCII keys are rejected (I13). |
| `Geth` | `KeyFoldVariant` is considered safe (Go folds the same way, F9), and so are `MethodEscaped` (geth unescapes the method, F43) and `EscapedValue` (geth rejects escaped hex, §11.6) once the Pending change lands. `UnknownKeys` stays unsafe. Only `ſ` and `K` are accepted as non-ASCII key runes. |
| `Nethermind`, `Reth`, `Erigon`, `Besu` | No relaxation until verified (§17.4) [U] |

Dialects never relax I1 to I12. `RpcDialect` is an enum; `RpcDialectInfo.For(RpcDialect)` returns the dialect's rules and `VerifiedAgainst` (node, version and toolchain). For `Geth` it reads "geth v1.17.10, Go 1.26 encoding/json (v1)" (today it names the node and version only). F9's fold set holds for that toolchain; if geth moves to `encoding/json/v2`, whose fold also removes `_` and `-`, F9 is re-verified (§19 R2). `RpcFlagSets.RawForwardingUnsafe(dialect)` MUST equal the set derived from `RpcDialectInfo` for every dialect (today it hard-codes `Geth`, which gives the same sets). Each dialect describes the latest stable release of its node. Older node versions are unsupported for pinned dialects; use `Unknown` with them.

### 6.7 Batches

| Input | Envelope | Writer output (§11.5) |
| --- | --- | --- |
| `[]` | `EmptyBatch` | One error object, -32600, `id: null` (`TryWriteRejection`) |
| Invalid JSON | `InvalidJson` | One error object, -32700, `id: null` |
| `[1, "a"]`, non-Strict | 2 items `NotAnObject` | An array of 2 errors, -32600, `id: null` |
| `[{…}]` | `IsBatch`, 1 message | An array with 1 element |
| Only valid notifications | All `Notification` | No body |
| More than `MaxBatchItems` | `BatchTooLarge` | One error object, -32005, `id: null` |
| `Strict` batch with an invalid item | `InvalidItem` | An array with one entry per item: invalid items get their own error (`id` as exposed, else `null`); valid requests get -32600 `Batch rejected` with their ids; valid notifications get nothing |
| `Strict` batch with duplicate ids | `DuplicateId` | The `InvalidItem` framing: an array with one entry per item; the offending items get their own -32600 error; other valid requests get -32600 `Batch rejected` with their ids; notifications get nothing |
| Batch mixing request-shaped and response-shaped items (I10) | `MixedBatch` | The `InvalidItem` framing, as for `DuplicateId` |

A notification (a request-shaped message with status `Success` and no `id`) never receives a response, whatever its disposition, because JSON-RPC 2.0 forbids responding to notifications. A failed item without an exposed id is answered with `id: null`. geth executes notifications, so rejecting one means it is simply not forwarded.

**Duplicate ids** are found by value among the exposed ids: numbers under the §10.3 `IntegerCanonical` equivalence (`1`, `1.0` and `1e0` are equal), strings after unescaping (`"a"` equals `"a"`), and `null` equals `null`; a string never equals a number. This is stricter than the raw-byte default of §10.3. Every message whose id repeats another's carries `DuplicateIdInBatch` in every profile.

**A batch of response-shaped items only** is not mixed (I10). Each item fails on its own: an item without `method` gets `MissingMethod` (14, which outranks `ForbiddenMember`, 33), and an item with a `method` and a `result` or `error` gets `ForbiddenMember` (I12). The envelope is `InvalidItem` in `Strict`, and `Success` with the failed items in `Compatible` and `Permissive` (§6.8).

### 6.8 Status precedence

- **Syntax errors** (`InvalidUtf8`, `InvalidJson`, `DepthExceeded`) are reported at their position in the document; the walk cannot continue past them.
- **All other statuses:** the walk records every applicable status, and the reported one is the **lowest numeric value** in `RpcParseStatus` (payload level) or `RpcMessageStatus` (message level). Appendix F lists both enums in precedence order. Per-message error offsets are available from `GetMessageError`.
- **Ties:** among equal message statuses the earliest offset wins. A batch-level status reports the first item that caused it: for `InvalidItem`, the first failing item that was not isolated; for `DuplicateId`, the first item whose id repeats an earlier one (the later item of the first pair); for `MixedBatch`, the first response-shaped item.
- **Envelope status when only messages fail:**
  - `Compatible` and `Permissive`: the envelope status stays `Success`, and the failures are on the messages.
  - `Strict` with a batch: any failing item makes the envelope `InvalidItem`. Two profile options govern this (§6.5): `IsolateNonObjectBatchItems` for non-object items and `IsolateFailingBatchItems` for object items that fail any other check. `Strict` sets both false; `Compatible` and `Permissive` set both true.
  - `Strict` with a single (non-batch) message: the envelope stays `Success`, and the message carries the failure.

  Consumers check both levels (§15.3).

## 7. Envelope API

### 7.1 Parser

```csharp
public sealed class RpcParser
{
    public RpcParser(RpcOptions options, RpcMethodRegistry registry);

    public RpcParseStatus TryParseRequest(ROS<byte> utf8, in RpcParseContext context, out RpcEnvelope envelope, out RpcParseError error);
    public RpcParseStatus TryParseRequest(in ReadOnlySequence<byte> utf8, in RpcParseContext context, out RpcEnvelope envelope, out RpcParseError error);
    public RpcParseStatus TryParseRequestBorrowed(ReadOnlyMemory<byte> utf8, in RpcParseContext context, out RpcEnvelope envelope, out RpcParseError error);
    public ValueTask<RpcParseResult> ParseRequestAsync(Stream body, long? declaredLength, RpcParseContext context, CancellationToken ct);

    // P5
    public RpcParseStatus TryParseResponse(ROS<byte> utf8, in RpcParseContext context, in RpcExpectation expectation, out RpcEnvelope envelope, out RpcParseError error);
    public RpcParseStatus TryParseResponseBorrowed(ReadOnlyMemory<byte> utf8, in RpcParseContext context, in RpcExpectation expectation, out RpcEnvelope envelope, out RpcParseError error);
    public ValueTask<RpcParseResult> ParseResponseAsync(Stream body, long? declaredLength, RpcParseContext context, RpcExpectation expectation, CancellationToken ct);
}

public readonly record struct RpcParseContext(RpcProtocol Protocol, RpcTransportKind Transport, long ExchangeId = 0, long ConnectionId = 0)
{ public RpcBudgetScope? BudgetScope { get; init; } }   // P5: charged alongside the pool (§5.5.3)
public readonly record struct RpcParseError(RpcParseStatus Status, int Offset, int MessageIndex);   // MessageIndex −1 = payload level
public readonly struct RpcParseResult   // not a record: synthesized equality would box the handle
{
    public RpcParseStatus Status { get; }
    public RpcEnvelope Envelope { get; }
    public RpcParseError Error { get; }
    public bool IsPayloadSuccess { get; }       // Status == Success and Envelope.IsValid; messages may still have failed
    public bool AllMessagesSucceeded { get; }   // IsPayloadSuccess, a valid envelope, Count > 0 and every message Success
    public void Deconstruct(out RpcParseStatus status, out RpcEnvelope envelope, out RpcParseError error);
}
```

- **Protocol:** `RpcParseContext.Protocol` is mandatory, and there is no inference. The caller supplies it, so a bad value is a caller programming error: every `RpcParser` entry point throws `ArgumentOutOfRangeException` for `RpcProtocol.Unknown` or an undefined value, before any rent, ingest or event. `Transport` drives `WebSocketOnlyOverHttp`.
- **Exchange id:** `ExchangeId` = 0 asks the parser to allocate one from `RpcEventHub.NextExchangeId()`.
- **Envelope returned:** after a successful ingest the envelope is valid, even if `Status != Success`, unless the status is `PayloadEmpty` or `ResourceExhausted`. On ingest failure it is `default`. `PayloadEmpty` and `ResourceExhausted` always give `default`, including a `PayloadEmpty` found by the walk (a whitespace-only or BOM-only body) and a `ResourceExhausted` from the walk's batch-id table.
- **Disposal:** callers always dispose valid envelopes, from ordinary code (§5.3.3).
- **Ids after errors:** after `InvalidUtf8`, `InvalidJson`, `DepthExceeded` or `TrailingContent`, no ids are exposed. After message-level failures an id is exposed only if its own token was valid. Writers emit `id: null` whenever no id is exposed. **Pending:** `IdKind` is `None` whenever no id is exposed.
- **Method and params after errors:** a message whose status is not `Success` is stored cleared (§5.4), so every path exposes no method and no params: the indexer and `GetRef`, `GetMethodName`, `GetFields`, `TryGetField`, `TryGetParam`, events (§13.4) and, from P2, `GetDescriptor`. A valid id is still exposed for the error reply. A failed message therefore cannot carry a decoy method name, as in `{"method":"eth_blockNumber","method":"debug_setHead"}`.
- **Result helpers:** `IsPayloadSuccess` is `Status == Success && Envelope.IsValid`; messages may still have failed. `AllMessagesSucceeded` is `IsPayloadSuccess && Envelope.IsValid && Count > 0` and every message's status is `Success`. Check `AllMessagesSucceeded`, or each message's status, before forwarding (§15.3).
- **Return value:** always `error.Status`.
- **Error offset**. For syntax and message statuses, `RpcParseError.Offset` is the absolute offset of the first offending byte. For the payload statuses 1 to 7 the rule depends on which stage raised the status:
  - **raised by ingest**, before the walk starts:
    - `PayloadTooLarge`: `Offset` is `MaxPayloadBytes`, the breach position, on every entry point and source, a stream refused on its declared length included. Example: a 5 MiB span under the 4 MiB request limit reports 4,194,304.
    - every other ingest failure (`ResourceExhausted` included): the source length for in-memory sources (span, sequence, borrowed), because every byte was handed to the library before the failure; the bytes actually received into the payload buffer, not counting a probe byte, for stream ingest. Example: a 10,000-byte span whose payload rent the budget refuses reports 10,000.
  - **raised by the walk** (`PayloadEmpty` for a whitespace-only or BOM-only body, `ResourceExhausted` from a refused batch-id table): the walk's position at the failure. For a whitespace-only or BOM-only body that is the source length. Example: a body of 12 spaces reports `PayloadEmpty` with `Offset` 12.
  - In both cases the payload-failure events (1001, 1004, 1005, 1006) carry `Bytes` equal to `Offset`.

  **Pending:** today a stream refused on its declared length reports 0 for `PayloadTooLarge`, the in-memory paths report 0 for `ResourceExhausted`, and the walk reports 0 for both of its statuses.
- **Exceptions:** input never throws. These signal caller programming errors or faults in consumer components:
  - `ObjectDisposedException`: a stale or `default` handle;
  - `ArgumentNullException`: a null stream, writer, options, registry or mapping;
  - `ArgumentOutOfRangeException`: a bad index, a bad protocol, a negative `declaredLength`, or a range `Slice` cannot resolve;
  - `InvalidOperationException`: a mutation not allowed in the current state (§11.3), or a borrowed memory manager that fails inside `GetPayload`;
  - `OperationCanceledException`: the caller's own token (§5.6);
  - an exception from a supplied pool, stream or clock that §5.5.6 and §5.6 do not map, which propagates unchanged; `Dispose` rethrows the first exception a supplied pool threw while returning buffers.

### 7.2 `RpcEnvelope`

Members marked with a phase arrive in that phase; the rest ship in P1.

```csharp
public readonly struct RpcEnvelope : IDisposable, IEquatable<RpcEnvelope>
{
    public bool IsValid { get; }                                  // computed (§5.3)
    public RpcParseStatus Status { get; }
    public RpcEnvelopeFlags Flags { get; }
    public RpcProtocol Protocol { get; }
    public RpcDirection Direction { get; }
    public RpcTransportKind Transport { get; }
    public long ExchangeId { get; }
    public bool IsBatch { get; }
    public int Count { get; }

    public RpcMessage this[int index] { get; }                  // by value, safe after a later Dispose; a failed message reads cleared (§5.4)
    public ref readonly RpcMessage GetRef(int index);           // zero-copy; invalid after Dispose; observes correlation updates; cleared when failed
    public (RpcMessageStatus Status, int Offset) GetMessageError(int index);

    public int PayloadLength { get; }
    public ROS<byte> GetPayload();                               // all PayloadLength bytes as received, BOM included. Pending: returns RpcByteSegments
    public ROS<byte> Slice(JsonRange range);                     // payload or arena bytes. Pending: returns RpcByteSegments
    public RpcWriteStatus CopyTo(JsonRange range, IBufferWriter<byte> destination);   // no public Memory accessor (§5.3)
    public bool TryGetCorrelatedIndex(int entry, out int responseIndex);              // P5: response envelopes, after correlation (§10.3)

    public ROS<RpcField> GetFields(int index);                   // empty for a failed message (§5.4)
    public bool TryGetField(int index, RpcFieldId id, out RpcField field);   // false for a failed message
    public bool TryGetParam(int index, int paramIndex, out RpcField field);  // false for a failed message
    public ROS<byte> GetMethodName(int index);                 // empty unless the message's status is Success (§7.1); always one span
    public ROS<byte> GetIdToken(int index);                     // empty if not exposed; always one span
    public bool TryGetIdInt64(int index, out long id);
    public RpcMethodDescriptor? GetDescriptor(int index);       // P2, with the registry; null for a failed message (MethodId 0)

    // P5: dispositions (requests, §11.3) and response actions (§12.3)
    public RpcDisposition GetDisposition(int index);
    public void SetForward(int index);
    public void Reject(int index, int code, ROS<byte> messageUtf8, ROS<byte> dataJson = default);
    public void RespondLocally(int index, ROS<byte> resultJson);
    public void Drop(int index);                                  // valid notifications only
    public RpcResponseAction GetResponseAction(int index);
    public void ReplaceResult(int index, ROS<byte> resultJson);
    public void ReplaceError(int index, int code, ROS<byte> messageUtf8, ROS<byte> dataJson = default);
    public void DropNotification(int index);                     // server notifications only

    public void Dispose();
}
```

- **`GetPayload()`** returns all `PayloadLength` bytes as received, including a leading byte-order mark that `Compatible` and `Permissive` skipped while parsing. For a borrowed payload it is the caller's memory; otherwise the envelope's pooled copy, never bytes read past the payload. It is checked when taken (R6) and throws `InvalidOperationException` when a borrowed memory manager fails. Forward it only under §15.3 rule 2. **Pending:** it returns `RpcByteSegments` (§5.10.5).
- **`Slice(range)`** throws `ArgumentOutOfRangeException` for a range outside the payload, outside one arena chunk's committed bytes, or crossing from payload into arena. **Pending:** it returns `RpcByteSegments`, and a payload range that crosses payload chunks is valid.
- **`CopyTo(range, destination)`** validates the range before touching the writer, so a stale handle neither grows the writer nor charges its budget. It returns `InvalidArgument` for a range `Slice` would reject or a writer that returns a span shorter than asked, and `ResourceExhausted` when a `PooledBufferWriter`'s budget refuses. It copies, re-checks the generation, and on a change clears what it copied and throws `ObjectDisposedException` before advancing the writer. A foreign writer is asked for one span of the whole range (all or nothing); **Pending:** a `PooledBufferWriter` destination reserves writer segments instead, and consumers SHOULD NOT copy a whole large payload into a `PipeWriter` this way (§16.5 migration notes).
- **`GetMethodName`** and **`GetIdToken`** always return one span; once the Pending caps of §5.10.4 land, they guarantee it for chunked payloads.
- Extension classes take the handle **by value** (`this RpcEnvelope env`), because it is 16 bytes.
- Every `ROS<byte>` that a disposition or action receives (P5) is copied into the arena and validated:
  - `messageUtf8` must be valid UTF-8, at most 1 KiB;
  - `resultJson` and `dataJson` must be single well-formed JSON values, at most `Limits.MaxInjectedJsonBytes` (default 1 MiB).

  Invalid input throws `ArgumentException`. This is the caller's error, not an input error.

### 7.3 Ids

- The raw id token is echoed byte for byte.
- `RpcIdKind.Integer` means a JSON integer that fits in `long` (decoded by `TryGetIdInt64`). `Number` means any other numeric form. `-0` decodes as 0 and is `Integer`.
- `IdKind` is `None` when the message has no exposed id (pending, §7.1).
- Correlation compares library-assigned ids when a plan exists, and raw bytes otherwise (§10.3).

### 7.4 Status to error mapping (`RpcErrorMapping`)

Writers use this exhaustive table. Consumers may override messages through `RpcErrorMapping.WithMessages(…)`, but not codes.

| Status | Code | Message | Suggested HTTP status |
| --- | --- | --- | --- |
| `InvalidUtf8`, `InvalidJson`, `DepthExceeded`, `TrailingContent`, `BomNotAllowed` | -32700 | Parse error | 400 |
| `InvalidRoot`, `EmptyBatch`, `InvalidItem`, `MixedBatch`, `DuplicateId`, `NotAnObject`, `DuplicateMember`, `FoldedMemberName`, `UnknownMember`, `InvalidEscape` (in a member name, or in the value of an envelope member: `jsonrpc`, `id`, `method`), `MissingJsonRpc`, `InvalidJsonRpc`, `InvalidId`, `NullId`, `IdNotIntegral`, `MissingMethod`, `InvalidMethod`, `MethodNotAscii`, `MethodEscaped`, `ForbiddenMember`, `UnexpectedServerNotification` | -32600 | Invalid Request | 200 |
| `MethodFoldVariant`; any unmatched method the consumer rejects | -32601 | Method not found | 200 |
| `InvalidParamsShape`, `TooFewParams`, `TooManyParams`, `DuplicateKey`, `FoldVariantKey`, `UnknownKey`, `EscapedValue`, `InvalidValue`, `InputDataMismatch`, `NonAsciiKey`, `InvalidEscape` (in a `params` value) | -32602 | Invalid params | 200 |
| `InvalidResponseShape`, `InvalidErrorObject` (response side; written only when relaying a substitute error) | -32603 | Internal error | 200 |
| `PayloadTooLarge`, `BatchTooLarge`, `KeyTooLong`, `TooManyMembers`, `IdTooLong`, `MethodTooLong`, `ParamsLimitExceeded`, `NestedLimitExceeded`, `TooManyFields`, `ArenaExhausted` | -32005 | Limit exceeded | 413 for `PayloadTooLarge`, otherwise 200 |
| `PayloadTooLong` (more bytes than the declared length) | -32600 | Invalid Request | 400; the host MUST close the connection (§5.9) |
| `PayloadEmpty`, `PayloadTruncated`, `PayloadAborted` | -32600 | Invalid Request | 400 |
| `PayloadTimeout` | -32005 | Limit exceeded | 408 |
| `ResourceExhausted` | -32603 | Internal error | 503 |
| `Undecided` disposition at merge time (§11.3) | -32603 | Request not processed | 200 |

**Pending.** Today `PayloadTooLong` maps to -32005 and 413, and `InvalidEscape` in the value of an envelope member maps to -32602; the rows above are the decided mapping. The Pending change replaces the per-message `bool` error context with three contexts (member name, envelope value, `params` value).

**API:**
- `RpcErrorMapping.Default`, and `WithMessages(ROS<KeyValuePair<RpcParseStatus, string>>, ROS<KeyValuePair<RpcMessageStatus, string>>)`.
- `GetCode(RpcParseStatus)`, `GetCode(RpcMessageStatus, bool inEnvelopeMember)`, and the matching `GetMessageUtf8` overloads. `inEnvelopeMember` is `true` for an `InvalidEscape` in a member name or in the value of an envelope member (-32600), and `false` for one in a `params` value (-32602). **Pending:** today the parameter is named `inMemberName` and `true` covers member names only. The rename is a pre-publish break, allowed by the pre-release policy (§16.5).
- `GetCode(RpcEnvelope, int)` and `GetMessageUtf8(RpcEnvelope, int)` read the message's `InvalidEscape` context from the envelope. They throw `ArgumentOutOfRangeException` for a `Success` message, and they equal what `TryWriteRejection` writes.
- `GetHttpStatus(RpcParseStatus)` and `GetHttpStatus(RpcMessageStatus)`.
- **Fixed messages:** "Batch rejected" and "Request not processed" cannot be overridden. An override for `InvalidEscape` applies in every context.

## 8. Methods and classification

### 8.1 Model

| Dimension | Type | Meaning |
| --- | --- | --- |
| Intent | `RpcIntent` | What the call does |
| Cost | `RpcCost` (`Low`, `Medium`, `High`, `Unbounded`) | The operational load on the node |
| Capabilities | `RpcMethodFlags` | What the call can affect, plus retry semantics |
| Risk level | `RpcRiskLevel` (`Low`, `Medium`, `High`, `Critical`) | A coarse default, assigned **explicitly per method** in Appendix A and overridable |

Policy MUST use flags, intent equality or risk-level equality. Enum ordering carries no meaning. The values are in Appendix F.

### 8.2 Registry

- **Building:** `RpcMethodRegistryBuilder` collects `RpcMethodDescriptor` records:

  ```csharp
  public sealed record RpcMethodDescriptor(string Name, RpcProtocol Protocol, RpcIntent Intent, RpcCost Cost,
      RpcRiskLevel RiskLevel, RpcMethodFlags Flags, RpcParamSchema Params, RpcResultSchema Result,
      RpcSubscriptionInfo? Subscription = null)
  { public bool IsPrefixRule { get; init; } }
  ```

- **Prefix rules** are registered as descriptors with `IsPrefixRule = true` and a prefix in `Name`, so they receive an `RpcMethodId` like any other method. A message matched by a rule therefore has a descriptor, flags and an intent.
- **Lookup** works on unescaped bytes:
  1. **Subscription dispatch** (F32):
     - A method ending in `_subscribe` is classified by `(namespace, first param)` against subscription-kind descriptors, such as `eth_subscribe:newHeads`, `debug_subscribe:traceChain` and `admin_subscribe:peerEvents`.
     - The first param is unescaped and must be a `STRING`. An unknown kind matches the namespace's `<ns>_subscribe:*` rule, or `*_subscribe:*` if there is none.
     - **Namespace and kind** (from P2). The namespace is the bytes of the unescaped method before its first `_`, as geth's `strings.Cut` takes it (`rpc/json.go:96-99`): `eth_subscribe` has namespace `eth`, and `debug_eth_subscribe` has namespace `debug`. The namespace is empty only when the method starts with `_` (for example `_subscribe`), and an empty namespace matches only `*_subscribe:*`. The suffix tests (`_subscribe`, `_unsubscribe`) run on the whole unescaped name before the exact lookup. The kind is the first element of an array `params`, decoded with the `STRING` grammar. A non-string first element, an empty array or non-array `params` classifies as `*_subscribe:*`.
     - A method ending in `_unsubscribe` in **any** namespace matches the `*_unsubscribe` descriptor (Intent `Unsubscribe`), because geth routes all of them to the connection's unsubscribe handler.
  2. Exact match in an open-addressing table (power-of-two size, at most 50% full). Building tries seeds from a fixed list until every probe sequence has length ≤ 4, and fails if none succeeds. A miss stops after 4 probes, so attacker-chosen names cost at most one hash plus four comparisons.
  3. On a miss, the Go-folded table (to detect `MethodFoldVariant`).
  4. Prefix rules, longest prefix first (at most 32 rules, linear).

  **Every prefix-rule descriptor carries `RpcMethodFlags.Unlisted` and an `Opaque` parameter schema**, so the message is flagged `OpaqueParams` (part of `InspectionIncomplete`). A prefix match is a hint about the namespace, never a classification.

  Method lookup in geth is exact [V: geth v1.17.10 rpc/service.go], so a fold variant never executes as the real method.
- **Ids:** `RpcMethodId` values are assigned at build time and are local to a registry. Persist names, never ids.
- **Built-ins and overrides:** `EvmMethods.Register(builder)` adds Appendix A and §8.3. `builder.Replace(name, descriptor)` overrides an entry; `builder.Add` adds provider extensions.

### 8.3 Prefix rules (EVM)

| Prefix | Intent | Cost | Risk | Flags |
| --- | --- | --- | --- | --- |
| `engine_` | ConsensusEngine | High | Critical | Privileged, Mutating |
| `admin_` | NodeAdmin | Medium | Critical | Privileged |
| `miner_` | Mining | Low | Critical | Privileged, Mutating |
| `clique_` | ConsensusEngine | Low | High | Privileged, NonStandard |
| `parlia_` | ConsensusEngine | Low | High | Privileged, NonStandard |
| `bor_` | ConsensusEngine | Low | High | Privileged, NonStandard |
| `personal_` | AccountManagement | Low | Critical | Signing, MayContainSecrets, UsesNodeKeys, Deprecated |
| `anvil_` | NodeMaintenance | Low | Critical | Privileged, Mutating, NonStandard |
| `hardhat_` | NodeMaintenance | Low | Critical | Privileged, Mutating, NonStandard |
| `evm_` | NodeMaintenance | Low | Critical | Privileged, Mutating, NonStandard |
| `ganache_` | NodeMaintenance | Low | Critical | Privileged, Mutating, NonStandard |
| `tenderly_` | NodeMaintenance | Low | Critical | Privileged, Mutating, NonStandard |
| `debug_` | NodeAdmin | Unbounded | Critical | Privileged, Mutating, FileSystemAccess. geth's `debug_` namespace contains chain rewinds, profilers that write files, and process controls (F32, Appendix A); named read-only methods override this rule. |
| `trace_` | Trace | Unbounded | High | NonStandard |
| `ots_` | Trace | High | Medium | NonStandard |
| `txpool_` | Mempool | High | Medium | PrivacySensitive |
| `wallet_` | Wallet | Low | Critical | WalletOnly. Wallet methods can grant session permissions or change what later signatures mean (named in Appendix A). |
| `eth_sign` | Sign | Low | Critical | Signing, UsesNodeKeys |
| `rpc_` | Metadata | Low | Low | PrivacySensitive |
| `eth_` | Unknown | High | High | |
| `net_` | Unknown | High | High | |
| `web3_` | Unknown | High | High | |
| `*_subscribe:*` (unknown subscription kind) | Subscribe | High | High | RequiresWebSocket, Stateful |
| `*_unsubscribe` | Unsubscribe | Low | Medium | RequiresWebSocket |
| (none) | Unknown | High | High | (`MethodId` = 0, no descriptor) |

Every row above also carries `Unlisted`. Unknown methods are never `Low`. Consumers MUST reject anything carrying `RpcMethodFlags.Unlisted` unless they allow it explicitly (§15.3).

## 9. EVM requests

### 9.1 Parameter kinds

`RpcParamKind` (Appendix F) is the only notation used by schemas and by Appendix A. Each kind names a grammar (§9.6) or a validated structure (§9.4, §9.5).

### 9.2 Parameter schemas

`RpcParamSchema` is an ordered list of `(RpcParamKind kind, bool optional)`, with `MinCount` (the number of leading non-optional entries) and `MaxCount` (the list length). Optional entries are always trailing.

### 9.3 Field ids (EVM ordinals)

| Ordinals | Fields |
| --- | --- |
| 0 to 19 | Call object: `CallFrom`, `CallTo`, `CallGas`, `CallGasPrice`, `CallMaxFeePerGas`, `CallMaxPriorityFeePerGas`, `CallMaxFeePerBlobGas`, `CallValue`, `CallNonce`, `CallData`, `CallInput`, `CallAccessList`, `CallChainId`, `CallBlobVersionedHashes`, `CallBlobs`, `CallCommitments`, `CallProofs`, `CallAuthorizationList`, `CallType`, `CallEffectiveInput` (synthetic: `input` if non-null, else `data`) |
| 20 to 25 | Filter: `FilterFromBlock`, `FilterToBlock`, `FilterBlockHash`, `FilterAddress`, `FilterTopics`, `FilterObject` |
| 26 | `Param`: every positional parameter records one `Param` field with its `ParamIndex` and its kind in `RpcFieldFlags.KindCode` |
| 27 to 63 | Reserved |

Positional values are found by index (`TryGetParam(msg, paramIndex)`), so methods with several parameters of one kind (`eth_resend`, `debug_storageRangeAt`) are unambiguous. Object kinds also record their member fields (ordinals 0 to 25).

`Secret` parameters are recorded as ranges only. They are never decoded, cached, logged or carried in events.

### 9.4 Extraction and deep validation

1. **When:** extraction runs when the message has a descriptor, `params` is an array, and the profile does not suppress it. Prefix-rule descriptors have an `Opaque…` schema, so their params are syntax-checked only and flagged `OpaqueParams`.
2. **Positions:** each element is matched to its schema position. Elements beyond `MaxCount` are flagged `ExtraParams` and never scanned for structure.
3. **Deep validation:** every declared structure is validated completely in the walk:
   - the call object;
   - the filter object;
   - block-id objects;
   - access-list entries;
   - authorisations;
   - state overrides;
   - block overrides and withdrawals;
   - storage-values requests;
   - the `eth_simulateV1` payload;
   - typed data (§9.11).

   Validation covers key tables (Appendix B), duplicate and fold checks (I7), map-key de-duplication by decoded value (F24), `EvmLimits`, and the grammar of every leaf.

   **In `Strict` and `Compatible`, a message is `Success` only if every interpreted value is valid.** `Permissive` records grammar failures as `Invalid` facts with `GrammarLenient` (part of `InspectionIncomplete`) instead of failing the message.
4. **Nulls:** a known key whose value is `null` records a field with `TokenKind = Null` and no presence bit, and it still takes part in duplicate detection. "Present" means present and non-null.
   - `to: null` and an absent `to` both mean contract creation. They differ in fact status (`Null` against `Absent`), and `ToNull` is flagged.
   - `to: "0x"` fails the grammar.
   - `input: null` with `data` present makes `CallEffectiveInput` point at `data`.
5. **Unknown keys:** an unknown key in a validated object is handled by profile (§6.5). `eth_simulateV1` override objects reject unknown keys in every profile, because geth does (F23).
6. **Opaque values:** `Opaque` values are syntax- and duplicate-checked only, and flagged `OpaqueParams`.
7. **Trace configs** (`TraceConfig`, `TraceCallConfig`) are validated objects (keys in Appendix B, F33):
   - `tracer` is extracted. A value that is not a built-in tracer name (`callTracer`, `prestateTracer`, `4byteTracer`, `flatCallTracer`, `muxTracer`, `noopTracer`, or absent for the struct logger) is flagged `CustomTracer`, because it may be JavaScript run in the node.
   - `timeout` is extracted. A value above `EvmLimits.MaxTraceTimeout` (default 5 s; geth's default) is flagged `TraceTimeoutOverride`.
   - `tracerConfig` stays opaque.
   - `TraceCallConfig`'s `stateOverrides` and `blockOverrides` are deep-validated like `eth_call`'s.
   - `TraceOutputUnbounded` is set whenever the struct logger runs (`tracer` absent) with `limit` absent or 0, whatever `disableStack`, `disableStorage`, `enableMemory` and `enableReturnData` say: the struct logger emits one entry per executed opcode, so its output grows with the gas used (F44) (from P3).
   - `TraceChainOverride` is set whenever `overrides` is present (F44) (from P3).
   - Both flags are in `RpcFlagSets.ResourceIntensive` (§15.3; bits in Appendix F).

### 9.5 EVM structural rules

- **Call object:**
  - I11 (`data` and `input` agree);
  - `commitments` and `proofs` must both be present or both absent, and if present `blobs` must be present;
  - `commitments` count = `blobs` count;
  - `proofs` count = `blobs` count or `blobs` count × 128 (F22);
  - `blobs` count ≤ `MaxBlobs`;
  - `authorizationList` is an array of authorisations (F26). All six keys are required. `chainId`, `r` and `s` are QUANTITY256, `nonce` is QUANTITY64, and `yParity` is exactly `0x0` or `0x1`. An authorisation with `chainId` = 0 is valid on every chain and is flagged `AuthorizationAnyChain`.
- **Access-list entry:** `address` (ADDRESS) and `storageKeys` (an array of exactly HASH32).
- **Filter object** (F27):
  - `fromBlock` and `toBlock` are `BLOCK_TAG`;
  - `blockHash` (`HASH32`) excludes `fromBlock` and `toBlock`;
  - `address` is an `ADDRESS` or a non-empty array of at most `MaxFilterAddresses`;
  - `topics` has at most 4 positions, each `null`, a `HASH32`, or an array of 1 to `MaxTopicAlternatives` `HASH32` (no `null` inside).
  - geth treats `address: []`, an empty inner topic array, and `null` inside an inner array as **wildcards** (F36). The library rejects these forms in every profile, so policy can never read "empty" as "none". A `null` topic position is exposed by the enumerator as an explicit wildcard.
- **Block-id object:** exactly one of `blockNumber` (QUANTITY64; geth also accepts tags here, F13, so this is narrower and safe) and `blockHash`, plus an optional `requireCanonical` (bool).
- **State override entry:** at most one of `state` and `stateDiff` (geth rejects both, F33); `code` is `DATA`; `balance` is `QUANTITY256`; `nonce` is `QUANTITY64`; `movePrecompileToAddress` is `ADDRESS`.
- **Block overrides** (F23): keys from Appendix B; values `number` (Q256), `difficulty` (Q256), `time` (Q64), `gasLimit` (Q64), `feeRecipient` (ADDRESS), `prevRandao` (HASH32), `baseFeePerGas` (Q256), `blobBaseFee` (Q256), `beaconRoot` (HASH32), `withdrawals` (an array of `{index: Q64, validatorIndex: Q64, address: ADDRESS, amount: Q64}`).
- **Simulate payload:** `blockStateCalls` (an array of `{blockOverrides?, stateOverrides?, calls?: call object[]}`), `traceTransfers?`, `validation?` and `returnFullTransactions?` (bools).
- **Storage-values request:** a map from `ADDRESS` to an array of `HASH32` (geth `map[Address][]Hash`; map keys are de-duplicated by value). The slots across the whole request total at most `MaxStorageSlotsTotal` (1,024, as geth, F42); more gives `NestedLimitExceeded` (P3).
- **State overrides, slot total:** the `state` and `stateDiff` slots across all state overrides of one message total at most `MaxOverrideSlotsTotal` (4,096); more gives `NestedLimitExceeded` (P3).

### 9.6 Value grammar (`EvmGrammar`)

The grammar runs over unescaped string content before any `DataTypes` parser. A non-string token where a string grammar is expected gives `InvalidValue`, unless the grammar allows numbers.

| Grammar | Strict rule | Notes |
| --- | --- | --- |
| `QUANTITY256` | `0x` + 1 to 64 hex digits, no leading zero except `0x0` | `0X` by profile |
| `QUANTITY64` | As above, at most 16 digits | |
| `DATA` | `0x` + an even number of hex digits (may be empty) | Vectorised |
| `ADDRESS` | `0x` + 40 hex digits | Optional EIP-55 check on mixed case |
| `HASH32` | `0x` + 64 hex digits | |
| `STORAGE_SLOT` | `0x` + 1 to 64 hex digits; leading zeros allowed | Narrower than geth, which also accepts no prefix, odd lengths and `""` (F20). There is no lenient decoding mode anywhere: values that fail a grammar are rejected or, in `Permissive`, recorded as `Invalid` facts. |
| `BLOCK_TAG` | `earliest`, `latest`, `pending`, `safe`, `finalized`, or QUANTITY64 ≤ 2⁶³−1. **No escapes in any profile** (geth does not unescape here, F13). | |
| `BLOCK_ID` | `BLOCK_TAG`, or a `HASH32` string, or a block-id object (§9.5) | |
| `QUANTITY_OR_DECIMAL` | QUANTITY64, a bare non-negative JSON integer, or a decimal string, all ≤ 2⁶⁴−1. **No escapes.** | F25 |
| `JSON_UINT` | A bare non-negative JSON integer ≤ 2⁶⁴−1, with no fraction, exponent or `-0` (`1.0` and `1e3` are rejected, as Go does) | |
| `JSON_INT` | A bare JSON integer within `int` range, with no fraction or exponent | `debug_*` arguments |
| `BOOL` | `true` or `false` | |
| `FLOAT_ARRAY` | An array of at most 100 JSON numbers in [0, 100], **strictly increasing**, with no `null` | geth's rules (`eth/gasprice/feehistory.go`) [V: geth source]; geth decodes `null` elements as 0, which the library rejects |
| `SUBSCRIPTION_ID` / `FILTER_ID` | A string of 1 to 66 bytes of printable ASCII, excluding `"` and `\` | geth emits quantity-shaped ids (F27); other nodes [U] |
| `STRING` | A string of at most 1 KiB, valid UTF-8 | Paths, tracer names |

Responses use the same grammars, with leniency set by the response profile.

Every grammar here runs on unescaped content that may, once §5.10 lands, lie in two windows of a chunked payload; §6.1 (long values) states how such values are read. Every `out ROS<byte>` result in §9 to §11 (calldata, revert data, `TryReadData`, sign payloads, typed-data strings) MUST be arena-decoded or a value of at most G bytes, so it is always one span.

### 9.7 Facts and enumerators (`EvmFacts`)

Every accessor is an extension on `RpcEnvelope` taking a message index. It returns `true` exactly when `status == RpcFactStatus.Present`, and caches successes and failures alike.

```csharp
bool TryGetFrom(this RpcEnvelope env, int msg, out Address value, out RpcFactStatus status);
bool TryGetTo(this RpcEnvelope env, int msg, out Address value, out RpcFactStatus status);        // Null ⇒ contract creation
bool TryGetValue(this RpcEnvelope env, int msg, out uint256 value, out RpcFactStatus status);
bool TryGetGas(this RpcEnvelope env, int msg, out ulong value, out RpcFactStatus status);
bool TryGetNonce(this RpcEnvelope env, int msg, out ulong value, out RpcFactStatus status);
bool TryGetChainId(this RpcEnvelope env, int msg, out uint256 value, out RpcFactStatus status);
bool TryGetFeeCaps(this RpcEnvelope env, int msg, out EvmFeeCaps caps, out RpcFactStatus status);
bool TryGetCalldata(this RpcEnvelope env, int msg, out ROS<byte> calldata, out RpcFactStatus status);
bool TryGetFunctionSelector(this RpcEnvelope env, int msg, out FunctionSelector selector, out RpcFactStatus status); // Absent if < 4 bytes
bool TryGetBlockId(this RpcEnvelope env, int msg, out EvmBlockId blockId, out RpcFactStatus status); // the method's block param
bool TryGetParamAddress(this RpcEnvelope env, int msg, int paramIndex, out Address value, out RpcFactStatus status);
bool TryGetParamHash(this RpcEnvelope env, int msg, int paramIndex, out Hash32 value, out RpcFactStatus status);
bool TryGetParamQuantity(this RpcEnvelope env, int msg, int paramIndex, out uint256 value, out RpcFactStatus status);
EvmAddressEnumerator       EnumerateFilterAddresses(this RpcEnvelope env, int msg);
EvmTopicFilterEnumerator   EnumerateFilterTopics(this RpcEnvelope env, int msg);
EvmAccessListEnumerator    EnumerateAccessList(this RpcEnvelope env, int msg);
EvmAuthorizationEnumerator EnumerateAuthorizationList(this RpcEnvelope env, int msg);
EvmStateOverrideEnumerator EnumerateStateOverrides(this RpcEnvelope env, int msg, int paramIndex);
EvmSimulateCallEnumerator  EnumerateSimulateCalls(this RpcEnvelope env, int msg);   // (blockIndex, callIndex, EvmCallView)
```

- **`EvmFeeCaps`:** `GasPrice?`, `MaxFeePerGas?`, `MaxPriorityFeePerGas?` and `MaxFeePerBlobGas?` (each a `uint256` with a presence bit), plus `Model` (`Legacy`, `Eip1559`, `Mixed`, `None`). It is composed from four per-field facts, each cached separately.
- **`EvmBlockId`** is cached in one fact. Number and hash are mutually exclusive, so the payload holds one or the other, and the kind, tag and `requireCanonical` go in the header bytes (§5.4).
- **Decoding:** a value that has already passed the grammar is decoded directly (hex into a stack span, then `Address.FromEvmBytes` or `new uint256(ROS<byte>)`). The lenient `DataTypes` text parsers are slower and accept Base58 and decimal (F17, F38). For `DATA`, the grammar check and hex decode are fused into one pass.
- **Raw transactions:** call-object facts return `NotApplicable` for `eth_sendRawTransaction`. Raw-transaction facts are in §9.9.
- **Enumerators** are `ref struct`s over already-validated ranges. `EvmCallView` exposes the same accessors as `EvmFacts` for nested call objects.
- **Fail-closed:** `Invalid` ≠ `Absent`. Consumers MUST treat `Invalid` as deny.

### 9.8 Calldata and ABI bridge

`EvmCalldata.TryDecodeCall(this RpcEnvelope env, int msg, ABIFunctionSchema schema, scoped in ABIDecodeLimits limits, out ABICallData call, out ABIStatus status)` decodes the arena calldata through `DataTypes`. The view borrows the arena until `Dispose`.

Every `in` parameter next to an `out` ref-struct view is declared `scoped in`. Otherwise the compiler rejects returning the view (CS8352). This is the `DataTypes` convention.

Limits: callers pass `ABIDecodeLimits.Default` from `DataTypes`, or their own valid limits. `TryDecodeCall` MUST reject `default(ABIDecodeLimits)` with `InvalidArgument` before decoding anything, so an unset limits value never decodes without bounds.

### 9.9 Raw transactions

```csharp
bool TryDecodeRawTransaction(this RpcEnvelope env, int msg, scoped in EvmRawTransactionOptions options,
    out EvmTransactionView view, out EvmRawTransactionInfo info, out EvmRawTransactionStatus status);
```

1. Check the `DATA` grammar, then hex-decode into the arena.
2. **Blob network wrapper:** if the first byte is `0x03` and the RLP list's first element is itself a list, unwrap it:
   - v0, `[tx_payload_body, blobs, commitments, proofs]` (EIP-4844): one proof per blob; or
   - v1, `[tx_payload_body, wrapper_version, blobs, commitments, cell_proofs]` (EIP-7594): `wrapper_version` must be 1, and `cell_proofs` = 128 × blobs (F37).

   v0 and v1 are told apart by whether the second element is a list, as geth does. Then:
   - check the counts against `blob_versioned_hashes` and `MaxBlobs` (6), and check item sizes (blob 131,072 bytes; commitment and proof 48 bytes). KZG is not checked;
   - record the sidecar in `info`. Then write `0x03` immediately before the encoded `tx_payload_body` (overwriting the last byte of the outer header in the arena, so no copy is needed) and use that range.
3. Call `RLPCalldataAdapter.TryRead(bytes, EvmTransactionForm.SignedTransaction, options.RlpLimits, …)`. `RlpLimits` defaults to `MaxEncodedBytes = MaxPayloadBytes / 2` and `MaxItems = 65,536`.
4. Types `DataTypes` does not support (for example `0x7e`, `0x64` to `0x6a`) give `UnsupportedType`. Callers MUST treat that as deny.
5. **RLP strictness:** trailing bytes, non-canonical integers and non-canonical sizes are rejected, matching geth's `rlp` errors (`ErrMoreThanOneValue`, `ErrCanonInt`, `ErrCanonSize`). `DataTypes`' RLP codec is strict and canonical; conformance tests pin this. Otherwise the signing hash and sender would be computed over bytes that geth reads differently.
6. **Facts:** `EvmRawTransactionInfo` exposes `Type`, `ChainId`, `Unprotected` (a pre-EIP-155 legacy transaction, replayable on any chain; geth refuses these over RPC by default), the sidecar summary and the authorisation count.

### 9.10 Signing hash and sender recovery

`EvmSigningHash.TryCompute(this RpcEnvelope env, int msg, out Hash32 hash, out EvmSigningHashStatus status)` works on the **RLP children** of the decoded transaction. `EvmTransactionView` does not expose every field (F16).
- **Typed** (`0x01`, `0x02`, `0x03`, `0x04`): index the list's direct children (`RLPData.TryIndexDirectChildren`), drop the last three (`yParity`, `r`, `s`), and write `type ‖ rlp(remaining children verbatim)` with `RLPWriter.TryWriteEncoded`. Then compute `Keccak256`.
- **Legacy:** read `v` through `RLPTypedExtensions.TryGetEvmLegacySignature`.
  - With EIP-155 (`v ≥ 35`), the payload is `rlp([first six children…, chainId, 0, 0])`.
  - With `v ∈ {27, 28}`, it is `rlp([first six children…])`, and the transaction is flagged `Unprotected`.
  - Any other `v` gives `InvalidSignature`.
- Type `0x04` includes the complete, signed authorisation tuples in the hashed payload. That follows automatically, because only the transaction's own last three children are dropped. Type `0x03` hashes the unwrapped body, without the sidecar.

The payload is written into the arena.

**Bounds before recovery** (`EvmSignatureBounds`), all failing as `InvalidSignature`:
- `r` and `s` lie in [1, n−1] for the secp256k1 order n;
- `s ≤ n/2` (EIP-2 low-s);
- `yParity ∈ {0, 1}`.

**Recovery** is delegated to an interface:

```csharp
public interface IEvmSignatureRecovery
{
    bool TryRecover(in Hash32 signingHash, byte yParity, in uint256 r, in uint256 s, out Address signer);
}
```

- **Sender:** `TryGetSender(this RpcEnvelope env, int msg, IEvmSignatureRecovery recovery, out Address sender, out RpcFactStatus status)` composes decode, hash, bounds and recovery, and caches the result.
- **Recovery budget** (P3). One secp256k1 recovery costs about 30 to 100 µs [U]. A 4 MiB payload of about 80 maximal type-4 transactions could ask for 20,480 recoveries, 0.6 to 2.0 s of CPU. Each envelope therefore counts the recoveries that `TryGetSender` and `EvmAuthorizationHost` perform; a cached result does not count. The recovery that would pass `EvmLimits.MaxSignatureRecoveriesPerPayload` (512, §6.2) is not performed, and its fact is `RpcFactStatus.LimitExceeded`, which consumers deny (§15.3 rule 11). 512 recoveries cost 15.4 to 51.2 ms per payload.
- **EIP-7702:** `EvmAuthorizationHost<TState>` is a struct adapter (`where TState : IEvmAccountStateProvider, allows ref struct`). It composes an `IEvmSignatureRecovery` with the consumer's state provider into `DataTypes`' `IEvmAuthorizationHost`, for `EvmAuthorizationProcessor.TryProcess<THost>(…, ref THost, …)`.

```csharp
public interface IEvmAccountStateProvider
{
    bool TryGetNonce(ulong chainId, in Address account, out ulong nonce);
    bool TryGetCode(ulong chainId, in Address account, out EvmAccountCode code);
}
```

### 9.11 EIP-712 typed data

- **Which methods:** `eth_signTypedData_v4` and `_v3` (v3 forbids arrays and recursive types; violations give `InvalidValue` under v3). Legacy `eth_signTypedData` (v1 array form) is recorded as a range, flagged `TypedDataLegacy`, and not parsed.
- **Object form:** walked in place.
- **String form** (as wallets send it): unescaped into the arena and parsed as a nested document, whose ranges point into the arena.
- **Inner invariants:** I1 to I8 apply to the inner document. Duplicate keys are always rejected, because wallets use JavaScript `JSON.parse` (last-wins) [U].
- **Numeric precision:** a JSON number above 2⁵³−1 used for an integer type is flagged `TypedDataImpreciseNumber` (rejected in Strict). A JavaScript wallet would display and sign the rounded value while this library sees the exact value.
- **Limits** (`TypedDataLimits`):

  | Limit | Default |
  | --- | --- |
  | Document | 256 KiB |
  | Depth | 16 |
  | Types | 64 |
  | Fields per type | 64 |
  | Array length | 1,024 |
  | Name length | 256 bytes (at most 2,046: a name must fit one guard, §5.10.4) |
  | Hashing work units per document | 4,000,000. A unit is one byte absorbed by Keccak, plus 32 per struct instance or array element visited. |
  | Hashing work units per payload | 8,000,000, about 8 MB of Keccak input: 13 to 27 ms at 300 to 600 MB/s [U] |
  | `encodeType` length | 16 KiB; longer gives `NestedLimitExceeded` |

- **Storage:** the parsed type table, domain facts and view state live in a pooled `TypedDataState`. It is rented per message on first use, owned by the envelope, and returned on `Dispose`. Its strings are arena ranges.
- **Tokenisers:** a nested document gets its own sub-range tokeniser (§6.1), which reports malformed JSON as a status (G5). At most `MaxNestedDocuments` are parsed per payload (§6.2).
- **Domain binding:** facts must describe what the signature actually covers.
  - The library rejects (`Strict`) or flags (otherwise) a document without `types.EIP712Domain`. eth-sig-util substitutes an empty type when it is missing, which gives a separator that binds nothing.
  - The library rejects or flags a `domain` object whose members differ from the fields declared in `EIP712Domain`.
  - Only declared, hashed domain fields are exposed as facts.
  - A missing `chainId` is flagged `TypedDataNoChainId`, and a missing `verifyingContract` is flagged `TypedDataNoVerifyingContract`.
- **`primaryType` = `EIP712Domain`:** wallets then hash only `0x1901 ‖ domainSeparator` [U: eth-sig-util behaviour]. This is rejected in `Strict` and flagged `TypedDataDomainPrimary` otherwise.
- **Structure (Strict):**
  - the root holds exactly `types`, `primaryType`, `domain` and `message` (unknown root keys follow the unknown-key rule);
  - every type is an array of `{name, type}` with unique names;
  - **type and field names are ASCII identifiers** (`[A-Za-z_$][A-Za-z0-9_$]*`). Go sorts names bytewise and JavaScript by UTF-16 code units, so the two diverge outside ASCII;
  - `int` and `uint` aliases are rejected (geth accepts them, wallets vary). Recursion through arrays is legal; direct self-reference without an array is rejected;
  - type strings follow the EIP-712 grammar (`bytes1` to `bytes32`; `uint8` to `uint256` and `int8` to `int256` in steps of 8; `bool`; `address`; `string`; `bytes`; struct names; `T[]` and `T[n]`);
  - all struct references resolve, and `primaryType` exists;
  - `EIP712Domain` uses only `name` (string), `version` (string), `chainId` (uint256), `verifyingContract` (address) and `salt` (bytes32);
  - `message` and `domain` conform to their types, with every field present;
  - **value forms:**
    - integers: decimal or hex strings within range, or JSON numbers with |v| ≤ 2⁵³−1 and no fraction or exponent;
    - `bool`: JSON `true` or `false` only (eth-sig-util coerces truthy strings);
    - `bytes` and `bytesN`: `DATA` of the right length (eth-sig-util UTF-8-encodes non-hex strings);
    - addresses: `ADDRESS`.

    Anything else is rejected in `Strict` and flagged otherwise.
- **Extra fields:** fields of `message` or `domain`, at any nesting depth, that are not declared in their type are rejected by geth/clef but ignored by eth-sig-util [V: geth `signer/core/apitypes`]. They are flagged `TypedDataExtraMessageFields`, because a user may see content that is not signed.
- **View:** `EvmTypedData.TryRead(this RpcEnvelope env, int msg, out EvmTypedDataView view, out EvmTypedDataStatus status)` exposes domain facts, `primaryType`, the type table, and `TryGetField(in EvmTypedDataPath path, …)` typed getters. `EvmTypedDataPath` is built from UTF-8 name segments and array indices.
- **Digest:** `TryComputeDigest(out Hash32 digest, out Hash32 domainSeparator, out Hash32 messageHash)`:
  - `encodeType` puts the primary type first, then every type it references, directly or through array element types, sorted bytewise by name. Unreferenced types are excluded;
  - `encodeType` and `typeHash` MUST be computed once per (document, type) and cached in `TypedDataState`, and the dependency closure once per document. Without the cache, a type whose dependency closure has an `encodeType` of about 128 KiB, hashed again for each of 13,600 nine-byte instances, drives 13,600 × 131,072 B ≈ 1.66 GiB of Keccak input per document; with it, each instance costs about 96 units, so even a 256 KiB document of such instances costs 262,144 / 9 × 96 ≈ 2.8 M units, under the 4 M limit;
  - `Keccak256` is one-shot (F38), so encoded data is hashed from scratch buffers rented from the pool, charged to the budget and returned when the digest completes, never appended to the arena (about 5 to 6 µs for a permit);
  - `hashStruct = keccak(typeHash ‖ encodeData)`;
  - the digest is `keccak(0x19 0x01 ‖ domainSeparator ‖ hashStruct(message))`;
  - it is bounded by the work units, per document and per payload, and tested against EIP vectors.
- **Recognisers** match **structure**, never names alone, and yield `EvmTypedDataKind` plus facts (owner, spender, token, amount, nonce, deadline):
  - `Erc2612Permit`;
  - `DaiPermit`;
  - `Permit2Single`, `Permit2Batch`;
  - `Permit2TransferFrom`, `Permit2BatchTransferFrom`, `Permit2WitnessTransferFrom`, `Permit2BatchWitnessTransferFrom`.

  - Fixed-shape permits are matched by the primary type's **type hash**, not by field names.
  - The Permit2 domain has no `version`, and some ERC-2612 tokens use `salt` instead of `chainId`; the recognisers allow for both.
  - Permit2 recognition reports whether `verifyingContract` is the canonical CREATE2 deployment, `0x000000000022D473030F116dDEE9F6B43aC78BA3` [U: confirm against the deployment].
  - The set is extensible through `IEvmTypedDataRecogniser`.

### 9.12 Signing payloads

`TryGetSignPayload(this RpcEnvelope env, int msg, out ROS<byte> payload, out EvmSignPayloadInfo info, out RpcFactStatus status)` decodes the payload. Parameter order differs: `eth_sign` takes `[address, data]` and `personal_sign` takes `[data, address, …]`.

`EvmSignPayloadInfo` flags: `IsHash32`, `IsUtf8Text`, `HasEip191Prefix`, `LooksLikeRlpTransaction`.

Wallets accept non-hex UTF-8 text for `personal_sign`, and MetaMask swaps the parameters when the first one looks like an address. Nodes require `DATA`. The library follows the node grammar: non-hex text gives `InvalidValue`, and the parameter order is fixed.

### 9.13 Solana readiness

These are reserved:
- `RpcProtocol.Solana = 2` and its field-id space;
- `RpcParamKind` codes 200 to 239;
- the protocol-neutral subscription metadata (`RpcSubscriptionInfo`: subscribe, unsubscribe and notification method names, and the notification result schema);
- `IRpcParamExtractor`.

Adding Solana needs no change to `RpcMessage`, `RpcField`, `RpcFact` or the parser core.

## 10. Responses

### 10.1 Expectation and response profile

`RpcExpectation` tells the parser what a response answers:

| Factory | Use |
| --- | --- |
| `ForEnvelope(RpcEnvelope request)` | Responses to a request envelope sent as is |
| `ForPlan(RpcForwardPlan plan)` | Responses to a forwarded batch with rewritten ids |
| `ForConnection(RpcWebSocketClient client)` | WebSocket inbound: responses to pending calls and server notifications for registered subscriptions |
| `None` | Untyped parsing (no correlation, no views) |

**Response invariants:** each response has an `id` and exactly one of `result` and `error`. `error` is an object with an integer `code`, a string `message` and an optional `data`. Server notifications have `method` and `params` and no `id`.

**Response profile:**

| Option | Strict | Compatible | Permissive |
| --- | --- | --- | --- |
| `jsonrpc` missing or not `"2.0"` | reject | flag | flag |
| `result` and `error` both present, one `null` | reject | use the non-null one, flag `ResultOrErrorNull` | same |
| Both non-null | reject | reject | reject |
| `error.code` not an integer within `int` | reject | reject | flag, `ErrorCode = 0` |
| `error.message` missing or not a string | reject | flag | flag |
| Unknown members | reject | ignore, flag | ignore, flag |
| Server notification over HTTP | reject | reject | flag |
| Duplicate **envelope** members (`jsonrpc`, `id`, `method`, `params`, `result`, `error`) in a response or server notification | reject (`DuplicateMember`) | reject (`DuplicateMember`) | reject (`DuplicateMember`) |
| Duplicate member names inside `result`, `error.data` or `params` | reject | flag `DuplicateKeysInResult` | flag |
| Value fails the grammar in a viewed field | view status `InvalidValue` | same | same |

**Duplicates:** results are relayed raw. If response duplicates were not rejected, a client that resolves duplicates last-wins (as JavaScript does) could see content different from what the library inspected. Views over flagged duplicates resolve last-wins, as JavaScript clients do, and report `DuplicateKey`. Server notifications (`eth_subscription`) carry an object `params` and are exempt from positional extraction.

**Method context:** correlation copies the correlated request's `MethodId`, `MethodFlags`, `Intent`, `Cost` and `RiskLevel` into each response message. The response envelope is then self-describing and outlives the request envelope.

### 10.2 Errors

`TryGetError(this RpcEnvelope env, int msg, out RpcErrorView error)` returns:
- `Code`, `Message` (range) and `Data` (range);
- `TryGetRevertData(out ROS<byte>)` for code `3` [U: execution-apis wording];
- `TryGetRevertReason` (decodes `Error(string)` and `Panic(uint256)`).

Codes other than `3` and the JSON-RPC 2.0 codes carry no portable meaning. geth uses -32000 as a generic default, -32002 for timeouts and -32003 for oversized responses (F19).

### 10.3 Correlation

```csharp
public static RpcCorrelationStatus Correlate(in RpcExpectation expectation, RpcEnvelope response, Span<int> responseIndexByEntry);
```

- `responseIndexByEntry` has one slot per expectation entry. The plan's entry count, or the request's message count, is available as `expectation.EntryCount`. Unanswered entries are set to −1.
- **The mapping is also stored in the response envelope** (a pooled side table), so the merger, interceptors and views can read it later with `TryGetCorrelatedIndex` without carrying a span. `HttpRpcTransport` and `RpcWebSocketClient` correlate automatically.
- **Exactly once:** every non-notification entry is answered exactly once. Missing, duplicate or unknown ids give `Mismatch`.
- **Whole-batch rejections** (F19) mark every unanswered entry `UpstreamBatchRejected` with the upstream code:
  - a non-array error with `id: null`;
  - a one-element array holding -32600 with the first entry's id, when there was more than one entry;
  - a one-element array holding -32600 with `id: null`, when every forwarded entry was a notification (geth picks "the first call", and there is none).
- **Truncation:** a **contiguous tail** of -32002 `request timed out` or -32003 `response too large` errors, with geth's exact messages, correlates normally and is flagged `UpstreamTruncated`. These codes are also ordinary EIP-1474 errors, so isolated occurrences are not flagged.
- **Ids:** with a plan they are library integers, and an upstream id matches only as a JSON integer token byte-equal to the decimal the builder wrote; any other form (`"5"`, `5.0`, `5e0` against entry 5) is an unknown id, `Mismatch`. With a plan the exact decimal token maps to its entry directly. Otherwise raw bytes, or by value under `IntegerCanonical`: `1`, `1.0`, `1e0` and `10E-1` are equal, and `-0` is 0. The comparison works on the normalised mantissa and exponent as text, never by building the number, so `1e<huge>` costs nothing. Duplicate detection among request ids uses the same equivalence. Without a plan, duplicate or `null` request ids give `Ambiguous`.
- **Matching cost**: without a plan, matching hashes a canonical form computed once per id (the `BatchIds` technique of §6.7), with every hit confirmed by comparing the forms: expected O(n), never pairwise.
- **Notification-only** expectations require an empty body (`UnexpectedBody` otherwise).
- **Registries:** request and response envelopes must come from the same registry (`RegistryMismatch`).
- **Scratch:** stack space for up to 32 entries; pooled beyond that.

### 10.4 Typed result views (`EvmResultReader`)

**`RpcResultSchema`** (Appendix F lists the kinds) also carries `MaxDepth`. The `Trace` default is 2,100, because call tracers nest two JSON levels per frame and the EVM allows 1,024 frames.

```csharp
RpcResultSchemaKind GetResultKind(this RpcEnvelope response, int msg);
bool TryReadQuantity(this RpcEnvelope r, int msg, out uint256 value, out EvmViewStatus status);
bool TryReadHash(this RpcEnvelope r, int msg, out Hash32 value, out EvmViewStatus status);
bool TryReadAddress(this RpcEnvelope r, int msg, out Address value, out EvmViewStatus status);
bool TryReadBool(this RpcEnvelope r, int msg, out bool value, out EvmViewStatus status);
EvmHashEnumerator EnumerateHashes(this RpcEnvelope r, int msg);          // HashArray, and the hash form of HashOrLogArray
bool TryReadSyncStatus(this RpcEnvelope r, int msg, out EvmSyncStatusView view, out EvmViewStatus status);
bool TryReadAccessListResult(this RpcEnvelope r, int msg, out EvmAccessListResultView view, out EvmViewStatus status);
EvmSimulateResultEnumerator EnumerateSimulateResults(this RpcEnvelope r, int msg);
bool TryReadData(this RpcEnvelope r, int msg, out ROS<byte> bytes, out EvmViewStatus status);
bool TryReadBlock(this RpcEnvelope r, int msg, out EvmBlockView view, out EvmViewStatus status);
bool TryReadHeader(this RpcEnvelope r, int msg, out EvmHeaderView view, out EvmViewStatus status);
bool TryReadTransaction(this RpcEnvelope r, int msg, out EvmTransactionObjectView view, out EvmViewStatus status);
bool TryReadReceipt(this RpcEnvelope r, int msg, out EvmReceiptView view, out EvmViewStatus status);
EvmLogEnumerator EnumerateLogs(this RpcEnvelope r, int msg);
EvmReceiptEnumerator EnumerateReceipts(this RpcEnvelope r, int msg);
bool TryReadFeeHistory(this RpcEnvelope r, int msg, out EvmFeeHistoryView view, out EvmViewStatus status);
bool TryReadAccountProof(this RpcEnvelope r, int msg, out EvmAccountProofView view, out EvmViewStatus status);
```

- **Views** are `ref struct`s with a presence mask and a range per field. Getters go through the grammar and then `DataTypes`.
- **Validation happens when a view is read:**
  - duplicate keys in a view object give `EvmViewStatus.DuplicateKey`;
  - unknown keys are counted and flagged, never fatal;
  - a `null` result gives `Null`.
- **Notifications:** a subscription result is read with the same views, via `GetResultKind` from the subscription's schema.

### 10.5 Large responses

Streaming is available only through `IRpcTransport.SendStreamingAsync` (§14.1). It copies the body to a destination stream and captures a bounded prefix (`RpcStreamCapture`).
- **Precondition:** a single non-batch request forwarded with `ForwardIdMode.Preserve`. Anything else returns `InvalidState` without sending.
- **Validation while streaming:** an incremental validator runs over the stream to check UTF-8 and JSON syntax, top-level shape, and that the top-level `id` equals the request id. On a mismatch the copy is aborted (`InvalidResponse`), and bytes already written cannot be recalled. The consumer is responsible for not committing a client response until streaming completes, for example by buffering the HTTP response or using trailers.
- **Open for P5:** the library's tokeniser reads complete payloads, one span or (pending) complete payload chunks; neither form is incremental. P5 either extends it to incremental input or justifies an incremental `Utf8JsonReader` (with saved state) for this path alone.
- **Not available:** response interceptors and views.
- **WebSocket:** `RpcWebSocketClient.SendStreamingAsync` returns `NotSupported`.

## 11. Writers and proxy composition

### 11.1 Writer conventions

- Writers write UTF-8 into `IBufferWriter<byte>`.
- Their operations are `Try*` methods returning `RpcWriteStatus` (`Success`, `ResourceExhausted`, `InvalidState`, `InvalidArgument`, and `NotCanonicalisable` from the canonicaliser, §11.6). A writer that returns a failure is faulted, and later calls return `InvalidState`.
- `PooledBufferWriter` rents its buffer from the pool and returns it on `Dispose` (or its finaliser, if never disposed); the writer object itself is not pooled. It is resettable and budget-aware. Its total is at most 1 GiB. `IBufferWriter<T>` has no failure channel, so `GetSpan` and `GetMemory` throw `InsufficientMemoryException` when the budget refuses growth or the total would pass 1 GiB; the library's own writers check first and return `ResourceExhausted`. **Pending:** the writer is segmented (§5.10.8).

P1 writer API:

```csharp
public ref struct RpcErrorWriter
{
    public RpcErrorWriter(IBufferWriter<byte> output);
    public RpcWriteStatus TryWriteError(ROS<byte> idToken, int code, ROS<byte> messageUtf8);
    public static RpcWriteStatus TryWriteRejection(RpcEnvelope envelope, RpcParseStatus status, RpcErrorMapping mapping,
        IBufferWriter<byte> output, out bool rejected, out int httpStatus);   // fails closed: rejected = true on any failure
}
public ref struct RpcBatchWriter
{
    public RpcBatchWriter(IBufferWriter<byte> output, bool isBatch);
    public RpcWriteStatus TryWriteError(ROS<byte> idToken, int code, ROS<byte> messageUtf8);
    public RpcWriteStatus TryComplete(out bool hasBody);   // hasBody false: no entry was written, send no body
}
public sealed class PooledBufferWriter : IBufferWriter<byte>, IDisposable
{
    public PooledBufferWriter(RpcBufferPool pool);
    public ROS<byte> WrittenSpan { get; }                  // Pending: removed; WrittenSegments and SliceWritten(int, int) return RpcByteSegments
    public int WrittenCount { get; }
    public Span<byte> GetSpan(int sizeHint = 0);
    public Memory<byte> GetMemory(int sizeHint = 0);
    public void Advance(int count);
    public void Reset();
    public void Dispose();
}
```

### 11.2 `RpcRequestWriter`

```csharp
public ref struct RpcRequestWriter
{
    public RpcRequestWriter(IBufferWriter<byte> output);
    public RpcWriteStatus TryBeginBatch();
    public RpcWriteStatus TryEndBatch();
    public RpcWriteStatus TryBeginRequest(long id, ROS<byte> methodUtf8);
    public RpcWriteStatus TryBeginNotification(ROS<byte> methodUtf8);
    public RpcWriteStatus TryParamAddress(in Address value);
    public RpcWriteStatus TryParamQuantity(in uint256 value);
    public RpcWriteStatus TryParamQuantity(ulong value);
    public RpcWriteStatus TryParamData(ROS<byte> bytes);
    public RpcWriteStatus TryParamHash(in Hash32 value);
    public RpcWriteStatus TryParamBool(bool value);
    public RpcWriteStatus TryParamBlockId(in EvmBlockId value);
    public RpcWriteStatus TryParamRawJson(ROS<byte> json);          // validated as one JSON value
    public RpcWriteStatus TryBeginCallObject();                       // flat API: no nested writer (a ref field to a ref struct is illegal, CS9050)
    public RpcWriteStatus TryCallTo(in Address value);
    public RpcWriteStatus TryCallFrom(in Address value);
    public RpcWriteStatus TryCallValue(in uint256 value);
    public RpcWriteStatus TryCallGas(ulong value);
    public RpcWriteStatus TryCallInput(ROS<byte> calldata);
    public RpcWriteStatus TryCallFees(in EvmFeeCaps caps);
    public RpcWriteStatus TryEndCallObject();
    public RpcWriteStatus TryEndRequest();
}
```

A `default(RpcRequestWriter)` has no output, and every call on it returns `InvalidState`. Writers never use `Utf8JsonWriter`; they emit bytes directly.

- The output is canonical JSON: `jsonrpc`, `id`, `method`, `params` in that order; lowercase hex; minimal quantities; no whitespace.
- `RpcIdAllocator` produces monotonically increasing `long` ids and is thread-safe.

### 11.3 Dispositions

Every request message has an `RpcDisposition`, stored in the envelope:

| Disposition | Set by | Merge result |
| --- | --- | --- |
| `Undecided` | Default for `Success` messages | An error (-32603 `Request not processed`), plus event `UndecidedMessage`. This is fail-closed. |
| `Forward` | `SetForward` | The upstream result or error |
| `Reject` | `Reject(code, message, data)`; automatic for non-`Success` messages, using `RpcErrorMapping` | The local error |
| `RespondLocally` | `RespondLocally(resultJson)` | The local result (for example a cache hit) |
| `Drop` | `Drop` (valid notifications only) | Nothing |

- `SetForward` on a non-`Success` message throws `InvalidOperationException`.
- Request interceptors (§12.2) may change dispositions.
- Automatic rejections cannot be overridden to `Forward`.

### 11.4 `RpcForwardBuilder` and `RpcForwardPlan`

```csharp
public static RpcWriteStatus Build(RpcEnvelope request, in RpcForwardOptions options, IRpcTransport target,
    IBufferWriter<byte> output, int startIndex, out RpcForwardPlan plan, out int nextIndex);
```

- **Ids** are allocated from `target.Ids`, the transport's own `RpcIdAllocator`. That allocator is the single owner of the id space on a WebSocket connection, so forwarded ids never collide with pending calls. A plan is bound to its transport, and sending it through another transport returns `InvalidState`.

- Writes every `Forward` message from `startIndex` onwards, up to `options.MaxUpstreamBatch`, and returns `nextIndex` (equal to `Count` when done). Callers loop when the upstream batch limit is smaller than the number of forwarded messages.
- **Exchange limits** (defaults per §14.5):
  - `RpcForwardOptions.MaxUpstreamBatch` defaults to `Request.Limits.MaxBatchItems` (100), stricter than geth's 1,000 (F15).
  - `RpcForwardOptions.MaxExchangeResponseBytes` (default `Response.Limits.MaxPayloadBytes`, 32 MiB; at least 64 KiB) bounds the response bytes received across every plan of one exchange. Once the count reaches the cap, no further plan is sent, and every remaining forwarded entry is answered with -32003 "response too large", geth's semantics for a batch response over its 25 MB cap (F19).
- **`ForwardIdMode.Rewrite`** (the default) replaces each id with an allocated integer. **`Preserve`** is allowed only for a single non-batch message, and only on a transport whose id space is per request (HTTP). A plan with `Preserve` sent through `RpcWebSocketClient` returns `InvalidState` without sending.
- **`ForwardBody`** defaults to the profile the envelope was parsed with: `Strict` → `Raw` (the bytes inspected); `Compatible` and `Permissive` → `Canonical` (§11.6). The builder reads the profile and dialect recorded in the envelope (§4.6).
- **Safety floor**. Raw mode and canonical mode share one safety floor. The builder MUST refuse, with `NotCanonicalisable` and event `ForwardFailed`, every message that:
  - in raw mode, carries a flag in `RpcFlagSets.RawForwardingUnsafe(d)`, where d is the dialect recorded in the envelope (canonical mode repairs these); or
  - in either mode, carries a flag in `RpcFlagSets.InspectionIncomplete`, unless the only such flag is `OpaqueParams` and the message's `MethodId` is in `RpcForwardOptions.OpaqueParamsAccepted`.

  `OpaqueParamsAccepted` is an immutable method-id set built against the registry; it defaults to empty. A refused message is never forwarded in the other mode as a fallback. `SetForward` is unchanged; the check runs when the body is built.
- **Notifications** are forwarded without ids over HTTP. On an upstream WebSocket connection the builder sends every forwarded message as a call with an allocated id, notifications included, and the client discards those responses on arrival (§14.3): geth answers each non-batch message in its own goroutine (F41), so responses cannot be attributed by order. A plan with only notifications sets `ExpectsNoResponse` on HTTP only.
- **Envelope ranges** (MAY from P6). An `RpcOutboundBody` MAY hold segments that reference request-envelope ranges instead of copies. The body then defers the envelope's release until its ownership ends, under the ownership rules of §14.1 applied to the envelope, and raw forwarding emits envelope ranges and the rewritten ids.
- **Plan handle:** `RpcForwardPlan` is a generation-checked pooled handle (like `RpcEnvelope`). It records entries of `(upstream id, request index)`, the registry identity and the exchange id.
- **Lifetime of the upstream body**: `SendAsync` can return as soon as response headers arrive, while the request content is still being written. This always applies to HTTP/2, and to an upstream that answers early, and `SocketsHttpHandler` may resend content after a stale connection fails. So the forward builder writes into a `PooledBufferWriter`, and the outbound body (`RpcOutboundBody`, §14.1) takes ownership of that writer's segments: they are returned only after serialisation has finished **and** the response has been disposed (or the body is disposed unsent). A generation or version check cannot protect memory that an asynchronous socket write reads after the check, so ownership, not a lease, protects it.
- **Order across plans:** when `MaxUpstreamBatch` splits a payload into several plans, they MUST be sent sequentially, in order. geth executes a batch sequentially, and dependent calls (send, then receipt) must not be reordered.
- **Single object or array:** with one forwarded message and a non-batch request, the payload is a single object; otherwise an array.

### 11.5 `RpcBatchMerger` and `RpcBatchWriter`

The merger takes plan responses one at a time. P5 settles the names; the shape is:

```csharp
// RpcPlanResponse = (RpcForwardPlan plan, RpcEnvelope response, RpcCorrelationStatus status, RpcTransportStatus transport)
RpcWriteStatus Begin(RpcEnvelope request, RpcPipeline? pipeline, IBufferWriter<byte> output);
ValueTask<RpcWriteStatus> TryAppendAsync(RpcPlanResponse response, CancellationToken ct);   // one plan, in plan order
ValueTask<RpcMergeResult> TryCompleteAsync(CancellationToken ct);            // Status, TruncatedEntries
// Drain mode (§5.9): WriteToAsync, the same steps with a PooledBufferWriter output drained to a Stream destination;
// P5 settles its parameter list.
```

- **Incremental merge**. The merger MUST merge incrementally, in request order, and MUST NOT require every plan response at once.
  - Plans are sent in order and each covers an ascending run of forwarded messages, so after plan k's response is correlated the merger writes every entry up to the last request index plan k covers.
  - The caller then disposes that response. At most one upstream response envelope is live per exchange.
  - Once the merge completes, the merger no longer reads the request envelope, and the caller MAY dispose it.
- **Output cap**. Before writing each entry, the merger checks the output against `MaxExchangeResponseBytes` + 256 × the request's message count. The 256-byte allowance per message covers restored client ids and framing, so rewriting a long client id never turns a response that fits into an error.
  - An entry that would pass the cap is replaced by -32003 "response too large": at most 208 bytes with a 128-byte id (`{"jsonrpc":"2.0","id":` 22 B, the id, `,"error":{"code":-32003,"message":"response too large"}}` 56 B and a separator). Replacement entries are exempt from the cap.
  - Synthesised -32003 entries have no upstream envelope to carry a flag. Event 4003 (`UpstreamTruncated`, `Count` = entries replaced) and `RpcMergeResult.TruncatedEntries` report them.
- **Drain mode**. `WriteToAsync(…, PooledBufferWriter output, Stream destination, …)` drains the output to `destination` with `DrainToAsync` (§5.9) whenever the undrained bytes exceed `RpcForwardOptions.MaxUndrainedOutputBytes` (default 1 MiB), before it appends the next plan. Undrained output is therefore at most max(1 MiB, the largest single entry). A drain failure ends the merge and reports the `RpcDrainStatus`; every segment is returned exactly once.
- **Order:** messages are written in request order, with client ids restored from `IdRange`, or `null` when an id is not exposed.
- **Content per message:** `Forward` entries use the correlated upstream result or error. If correlation or transport failed, the entry gets an error (-32603) and event `ForwardFailed`.
- **Hooks:** response interceptors run before writing, if a pipeline is supplied (§12.3), and response actions apply. `UpstreamErrorPolicy` applies to upstream errors:
  - `PassThrough`;
  - `Sanitise` (default): keep `code`; cap `message` at 256 bytes (cut on a UTF-8 boundary) with control characters escaped; keep `data` only for codes 3 to 6 (revert data, sync-timeout transaction hash, expected nonce; §11.8), capped at 64 KiB; drop it otherwise;
  - `Replace`: a generic error with the same code.
- **Framing** follows §6.7.
  - `RpcBatchWriter` (a `ref struct`) frames the entries it is given. The caller omits valid notifications. An item without an exposed id gets `id: null`, and a single-element batch is still an array.
  - A batch writer with no entries produces **no body** (`TryComplete` reports `hasBody = false`).
  - Payload-level rejections, including `EmptyBatch`, are written by `RpcErrorWriter.TryWriteRejection` as one error object.

### 11.6 `RpcCanonicaliser`

`RpcCanonicaliser` rewrites a message so that its bytes say exactly what the library interpreted. **It must never make acceptable a request that a node would have rejected.**

**Precondition:** canonicalisation runs only on messages that:
- have `Status == Success`;
- have no fact with status `Invalid`;
- carry no flag in `RpcFlagSets.InspectionIncomplete`, except `OpaqueParams` on a method in `RpcForwardOptions.OpaqueParamsAccepted`; opaque regions of such a message are copied byte for byte.

Any other message returns `RpcWriteStatus.NotCanonicalisable`. The forward builder then fails that message (event `ForwardFailed`), and it is never forwarded raw as a fallback.

| Deviation in the input | Canonical output |
| --- | --- |
| Member order, whitespace | Repaired (canonical order, no whitespace) |
| Escaped method or keys | Repaired (unescaped) |
| Fold-variant known key (`"To"`) | Repaired (canonical spelling) |
| Unknown key in a validated object | Dropped (`DropUnknownKeys = true` by default; the key was not interpreted, so a node must not see it) |
| Unknown envelope member | Dropped |
| `jsonrpc` missing | Preserved (still missing; geth rejects it) |
| `jsonrpc` other than `"2.0"` | Refused (`NotCanonicalisable`) |
| Escaped string in a value | Refused. geth's hex decoders do not unescape (`common/hexutil/json.go`), so unescaping would repair a value geth rejects. |
| `0X` prefix, uppercase hex digits | Preserved as written. geth accepts both, so normalising them changes nothing, and preserving them keeps the bytes as close as possible to the input. |
| Opaque params, typed-data `message` | Copied verbatim (already duplicate-checked), only when accepted under the precondition above; otherwise refused |

**Never dropped:** a key whose value was interpreted (every known key is either preserved or the message is refused).

### 11.7 `RpcRedactor`

`RpcRedactor` writes a bounded, log-safe copy of a message:
- `Secret` params become `"***"`;
- for `MayContainSecrets` methods, the whole `params` becomes `"***"` unless every position has a known non-secret kind;
- long `DATA` values become `"0x<len>:<first 8 bytes>…<last 8 bytes>"`;
- typed-data `message` content is optionally masked.

### 11.8 Error codes (`RpcErrorCode`, `int`-backed)

| Code | Name | Source |
| --- | --- | --- |
| -32700 | `ParseError` | JSON-RPC 2.0 |
| -32600 | `InvalidRequest` | JSON-RPC 2.0 |
| -32601 | `MethodNotFound` | JSON-RPC 2.0 |
| -32602 | `InvalidParams` | JSON-RPC 2.0 |
| -32603 | `InternalError` | JSON-RPC 2.0 |
| -32000 | `InvalidInput` (generic server error in geth) | EIP-1474 |
| -32001 | `ResourceNotFound` | EIP-1474 |
| -32002 | `ResourceUnavailable` (timeout in geth) | EIP-1474 |
| -32003 | `TransactionRejected` (response too large in geth) | EIP-1474 |
| -32004 | `MethodNotSupported` | EIP-1474 |
| -32005 | `LimitExceeded` | EIP-1474 |
| -32006 | `JsonRpcVersionNotSupported` | EIP-1474 |
| 3 | `ExecutionReverted` (`data` = hex revert bytes) | geth `internal/ethapi/errors.go` [V: geth source] |
| 4 | `SyncTimeout` (`eth_sendRawTransactionSync`; `data` = transaction hash) | geth [V: geth source] |
| 5, 6 | EIP-7966 errors (`data` = hash or expected nonce) | EIP-7966 [V: geth source] |
| -38000 to -38099 | `eth_simulateV1` errors | geth simulate [V: geth source] |

Codes 5 and 6 (EIP-7966) and -38000 to -38099 (`eth_simulateV1`) have no `RpcErrorCode` members; they are handled as plain `int`. The enum's members are the rows from -32700 to `SyncTimeout = 4`.

The library reserves no codes for consumer denials. The library's own limit errors use the EIP-1474 codes: -32005 "limit exceeded" and -32003 "response too large" (§14.5). geth's equivalents are -32003 for oversized responses and -38026 for client limits (F42).

### 11.9 `RpcFilterMap` (from P5)

geth filters are **node-global** and addressed by id (F27). Any client that learns or guesses an id can poll or uninstall another tenant's filter, and load-balanced upstreams break filters silently. `RpcFilterMap` is transport-independent and lives in `Proxy/`; HTTP proxies and WebSocket relays use the same map.
- **Tenant:** the key is the tenant's budget scope (`RpcBudgetScope`, §5.5.3). A filter-method message whose exchange carries no budget scope is refused (-32005, event `ForwardFailed`), unless the map was built single-tenant (`RpcFilterMap(singleTenant: true)`; P5 settles the name), so a multi-tenant host that creates no scopes never shares one tenant's filters.
- **Hooks:** a request interceptor translates ids, and a response action rewrites the results of the filter-creating methods.
- **Ids:** the map issues tenant-scoped filter ids from a cryptographic RNG; translates them on `eth_getFilterChanges`, `eth_getFilterLogs` and `eth_uninstallFilter`; pins each filter to the upstream that created it; and rejects ids the tenant does not own.
- **Flag:** the creators `eth_newFilter`, `eth_newBlockFilter` and `eth_newPendingTransactionFilter`, and the three methods above, carry the message flag `TenantBoundId` (from P2, when the registry classifies them).
- **Limits** (§14.5): `MaxFilters` 10,000 per map and 64 per tenant; a creation above either gives -32005. An entry expires after 5 minutes without a poll, matching geth (F42).
- **Consumer rule:** §15.3 rule 13.

## 12. Interception pipeline

### 12.1 Purpose and shape

The pipeline lets consumers observe and change traffic at defined points without forking the library. Typical uses:
- authorisation and policy;
- caching (answering locally);
- data-loss prevention and redaction of results;
- result validation;
- custom metrics;
- fault injection in tests.

`RpcPipeline` is immutable and thread-safe, built by `RpcPipelineBuilder`. Two mechanisms cover the two kinds of concern:

| Mechanism | Granularity | Interfaces |
| --- | --- | --- |
| Interceptors | One envelope; message-level decisions | `IRpcRequestInterceptor`, `IRpcResponseInterceptor`, `IRpcNotificationInterceptor` |
| Middleware | One upstream send; wraps the transport call | `IRpcTransportMiddleware` |

These run the pipeline:
- `HttpRpcTransport` and `RpcWebSocketClient`, for sends, responses and notifications;
- `RpcWebSocketServerConnection`, for inbound client requests and outbound notifications;
- `RpcBatchMerger`, so that codec-only consumers who bring their own transport get the same response hooks.

### 12.2 Request interceptors

```csharp
public interface IRpcRequestInterceptor
{
    ValueTask OnRequestAsync(RpcRequestHookContext context, CancellationToken ct);
}

public readonly struct RpcRequestHookContext
{
    public RpcEnvelope Request { get; }          // read access + dispositions (§11.3)
    public long ExchangeId { get; }
    public RpcTransportKind Transport { get; }
    public RpcEndpoint? Endpoint { get; }        // null on the server side
    public RpcExchangeItems Items { get; }       // per-exchange state for interceptors (§12.5)
    public RpcEventHub Events { get; }
}
```

- **When:** request interceptors run after parsing and before forward building. On the client side this is inside `SendAsync`, before the body is built. On the server side it is when an inbound message is received.
- **What they can change:** dispositions only: `Reject`, `RespondLocally`, `Drop`, and `SetForward` on an `Undecided` message. They cannot change request bytes (§1.3).
- **Order:** registration order. Every interceptor sees the dispositions set by the ones before it.

### 12.3 Response interceptors and response actions

```csharp
public interface IRpcResponseInterceptor
{
    ValueTask OnResponseAsync(RpcResponseHookContext context, CancellationToken ct);
}

public readonly struct RpcResponseHookContext
{
    public RpcEnvelope Request { get; }          // may be default when the request was composed by RpcRequestWriter
    public RpcEnvelope Response { get; }         // correlated; read access, response actions, TryGetCorrelatedIndex
    public RpcForwardPlan Plan { get; }          // default when no plan was used
    public RpcCorrelationStatus Correlation { get; }
    public RpcTransportStatus TransportStatus { get; }
    public int HttpStatus { get; }
    public long ExchangeId { get; }
    public RpcExchangeItems Items { get; }
    public RpcEventHub Events { get; }
}
```

- **When:** after parsing and correlation, before the result reaches the caller or the merger. The context is a plain `readonly struct`, safe across `await`. The correlation mapping lives in the response envelope (§10.3), so it can be read with `Response.TryGetCorrelatedIndex(entry, out index)`.
- **Response actions**, per response message:

  | Action | Effect |
  | --- | --- |
  | `Continue` | Default |
  | `ReplaceResult(resultJson)` | The result is replaced. The JSON is validated (§7.2). |
  | `ReplaceError(code, message, data)` | The message becomes an error response |
  | `DropNotification` | Server notifications only: not delivered |

- **Effects on the client path** (`SendAsync` returning an envelope): if any action other than `Continue` is set, the transport writes a new payload with the actions applied, parses it again into a fresh envelope (so invariants, ids and views hold), disposes the original, and flags the messages `Mutated`. This costs one rewrite, and only when something was mutated.
- **Effects on the proxy path** (`RpcBatchMerger`): actions apply while writing, with no re-parse.
- **Order:** reverse registration order (onion order relative to request interceptors).
- **Ids cannot change.** Correlation is fixed before interceptors run, and client ids are restored after them.

### 12.4 Notification interceptors

```csharp
public interface IRpcNotificationInterceptor
{
    ValueTask OnNotificationAsync(RpcNotificationHookContext context, CancellationToken ct);
}
```

- **Client side:** runs for every server notification on a `RpcWebSocketClient` before delivery to the subscription sink.
- **Relay side:** runs for every notification written by `RpcWebSocketServerConnection` before it reaches the client.
- **Context:** the notification envelope; the subscription (`RpcSubscriptionInfo`, upstream and client subscription ids); the connection id; items; events.
- **Allowed changes:** `ReplaceResult` and `DropNotification`.

### 12.5 Transport middleware

```csharp
public interface IRpcTransportMiddleware
{
    ValueTask<RpcTransportResult> InvokeAsync(RpcOutboundRequest request, RpcTransportNext next, CancellationToken ct);
}

public readonly struct RpcTransportNext
{
    public ValueTask<RpcTransportResult> InvokeAsync(RpcOutboundRequest request, CancellationToken ct);
}
```

- **What it wraps:** each upstream send, in registration order (outermost first). The innermost `next` is the real transport.
- **Construction:** the chain is built once. `RpcTransportNext` is a struct holding the pipeline and an index, so invoking it allocates nothing.
- **Uses:** retries (honouring `RpcMethodFlags.Idempotent`, which the request's descriptors expose through `RpcOutboundRequest.Request`), hedging, circuit breaking, caching and timing. A retry calls `next` again, and the transport builds a fresh `HttpRequestMessage` per attempt (F29). A retry after `OutcomeUnknown` (§14.3) is safe only for idempotent methods.
- **Ownership:** a middleware that discards a result MUST dispose its envelope. One that synthesises a result MUST supply an envelope from the parser.
- **`RpcExchangeItems`:** a pooled per-exchange bag with four `object?` slots and a typed `Get<T>(RpcItemKey<T>)` / `Set` API, returned with the exchange. Unused, it costs nothing.

### 12.6 Failure handling

- **Containment:** interceptor, middleware and event-sink exceptions (sinks: §13.3) are the **only** arbitrary exceptions the library catches. Each interceptor or middleware fault emits event `InterceptorFaulted` (Error, with the exception attached) and is handled by `RpcInterceptorOptions.FailurePolicy`:
  - **`FailClosed`** (default). A request interceptor fault rejects every undecided message with -32603. A response interceptor fault replaces every affected message with -32603. A middleware fault becomes `RpcTransportStatus.InterceptorFailed`.
  - **`Ignore`.** The fault is logged as an event and processing continues as if the interceptor had not run.
- **Deadline** (from P5). The proxy pipeline owns one pooled deadline source per exchange (`RpcExchangeDeadline`: one CTS and one `ITimer`, reset with `TryReset` and replaced after firing, as §5.6 does). It is independent of any transport. `RpcInterceptorOptions.Timeout` (default 5 s per exchange stage) arms it, and its token is passed to every interceptor call of the stage. No per-call linked token is created.
  - On expiry the pipeline stops awaiting the interceptor, emits event 6002 `InterceptorTimedOut`, and handles the expiry as a fault under `FailurePolicy`: `FailClosed` (the default) rejects the stage's affected messages with -32603, as for any fault; `Ignore` continues without the interceptor's result.
  - **Context invalidation** (from P5). At expiry, under every `FailurePolicy`, the pipeline invalidates the stage's hook context before it applies the policy. The context carries a stage generation, the same convention as the envelope handle's generation check (§5.3.2): every mutation made through it after expiry (`SetForward`, `Reject`, `RespondLocally`, `Drop`, `ReplaceResult`, `ReplaceError`, `DropNotification`, and `RpcExchangeItems.Set`) throws `ObjectDisposedException` and changes nothing. A late `SetForward` therefore never overwrites a fail-closed rejection, and under `Ignore` the quarantined task cannot race the processing that continued (an envelope is not thread-safe, §4.5). Reads stay valid, because the envelope's release is deferred (next item). The exception surfaces in the interceptor's own task, which the pipeline no longer awaits and never rethrows.
  - An interceptor that ignores its token is quarantined, as ingest does (§5.6): the request envelope's release is deferred until the interceptor's task completes, so a late read never sees a recycled state; its bytes stay charged to the budget meanwhile; a counter (`ew.rpc.pipeline.quarantined`, P6) reports such tasks.
  - A task that never completes holds its envelope until the process ends. That is a fault in consumer code (§15.1 item 4), contained but not reclaimable.
  - The quarantine and the context invalidation apply under both policies. Pipelines outside the proxy path arm the same deadline per call (P6).
- **Cancellation:** the caller's token flows to every interceptor and middleware.
- **Visibility:** interceptors see unredacted data, including secrets. That is a deliberate capability, and the consumer is responsible for what interceptors do with it.

## 13. Events and diagnostics

### 13.1 Channels

| Channel | For | Cost when unused |
| --- | --- | --- |
| `IRpcEventSink` | In-process structured events for logging and diagnostics (the primary integration point; never an audit log, §13.3) | One field read and a mask test |
| `RpcEventSource` (`EventSource` named `EccentricWare-Web3-RPC`) | Out-of-process capture (`dotnet-trace`, `dotnet-monitor`, ETW, EventPipe) | `IsEnabled()` check |
| `Meter` (`EccentricWare.Web3.RPC`) | Metrics | None without listeners |
| `ActivitySource` (`EccentricWare.Web3.RPC`) | Distributed traces | `HasListeners()` check |

**Native AOT:** `EventSource` is off by default under .NET 10 Native AOT and must be enabled with the `EventSourceSupport` feature switch [V: P0 AOT smoke]. Sinks, metrics and activities do not depend on it.

### 13.2 Event model

```csharp
public interface IRpcEventSink
{
    bool IsEnabled(RpcEventLevel level, RpcEventCategory category);
    void OnEvent(in RpcEvent e);                 // synchronous; SHOULD return promptly and SHOULD NOT block; an exception is contained (§12.6, §13.3)
}

public readonly struct RpcEventId : IEquatable<RpcEventId> { public int Value { get; } /* … */ }   // a struct, not an enum: consumer ids are open-ended (§13.3)

public readonly ref struct RpcEvent
{
    public RpcEvent(RpcEventId id, RpcEventLevel level, RpcEventCategory category);

    public RpcEventId Id { get; }                // stable numeric id (§13.4)
    public RpcEventLevel Level { get; }          // values match Microsoft.Extensions.Logging.LogLevel
    public RpcEventCategory Category { get; }
    public DateTimeOffset Timestamp { get; init; }     // from RpcOptions.Time
    public long ExchangeId { get; init; }
    public long ConnectionId { get; init; }            // 0 when not WebSocket
    public int MessageIndex { get; init; }             // −1 when not message-specific
    public RpcMethodId MethodId { get; init; }
    public ROS<byte> MethodName { get; init; }         // registered names only; empty otherwise (unless IncludeUnlistedMethodNames)
    public int Status { get; init; }                   // the status enum value named by StatusKind
    public RpcStatusKind StatusKind { get; init; }     // Parse, Message, Transport, Correlation, WebSocketClose, …
    public int ErrorCode { get; init; }
    public int HttpStatus { get; init; }
    public long Bytes { get; init; }
    public long Count { get; init; }                   // message count (1004), suppressed count (9001), faults since the last report (9002)
    public RpcEventId RelatedId { get; init; }         // the suppressed id (9001) or the event being delivered when a sink faulted (9002)
    public TimeSpan Duration { get; init; }
    public RpcMessageFlags Flags { get; init; }
    public ActivityTraceId TraceId { get; init; }
    public ROS<byte> Excerpt { get; init; }            // redacted, only when IncludeExcerpts is on (§13.5)
    public Exception? Exception { get; init; }         // interceptor faults and unexpected transport failures only
    public int FormatMessage(Span<char> destination);  // human-readable text, no allocation; returns the chars written
}
```

- **Construction:** an event is built with its id, level and category, plus `init` properties.
- **`ExchangeId`** comes from `RpcEventHub.NextExchangeId()`, a process-wide monotonic 64-bit counter: ids start at 1 and increase strictly in one global order. **Pending:** the counter moves onto its own cache line (a private nested `ExchangeIdCounter` held in a `static readonly` field, the value at byte offset 64 with a padded tail), so no other field shares its line; the increment and the order are unchanged. Per-thread id blocks would change the public order and stay open for R-F, where they need an explicit decision. It correlates every event, activity and log line for one client payload, including its forward plans and upstream responses.
- **Activities:** `TraceId` is the current `Activity`'s trace id, stamped on delivery, if there is one; 9001 carries none and 9002 copies the faulted event's (§13.3). Library activities carry the exchange id as the tag `ew.rpc.exchange_id`.
- **`FormatMessage`** writes whole fields only: when `destination` is too short, the text ends after the last field that fits, and 0 is written if the header does not fit. Truncation is silent: there is no signal that text was dropped, so a caller that needs every field formats from the event's properties itself.

### 13.3 Hub, sinks and buffering

```csharp
public sealed class RpcEventHub
{
    public const int DefaultRateLimit = 100;
    public static RpcEventHub Disabled { get; }                  // no sinks; every event disabled
    public int RateLimit { get; }
    public bool IncludeUnlistedMethodNames { get; }
    public static long NextExchangeId();
    public bool IsEnabled(RpcEventLevel level, RpcEventCategory category);
    public bool Emit(in RpcEvent e);

    public sealed class Builder
    {
        public Builder AddSink(IRpcEventSink sink);
        public Builder SetLevel(RpcEventId id, RpcEventLevel level);        // catalogue ids only (§13.4)
        public Builder SetRateLimit(int perSecondForWarningAndBelow);       // 0 (unlimited) to 10,000,000; default 100
        public Builder IncludeUnlistedMethodNames(bool value);
        public Builder UseTimeProvider(TimeProvider time);                 // must equal RpcOptions.Time (§4.6)
        public RpcEventHub Build();
    }
}
```

`RpcEventId.MinConsumerId` is 60000. `RpcOptions.Builder.UseEvents` takes a builder, so each `RpcOptions` builds its own hub (§4.6).

- **Fan-out:** the hub is immutable once built and fans out to its sinks in registration order. Before building any event it checks a combined level and category mask, fixed at build time, so disabled events cost one field read and a mask test.
- **Sink faults:** a sink that throws is caught and counted (an internal counter until P6 exposes the metric `ew.rpc.events.sink_faults`). Event `EventSinkFaulted` (9002) goes to every other sink, earlier ones included, at most once a minute per sink registration; it copies the trace id of the event that faulted.
- **Rate limiting**: `SetRateLimit(n)` gives one token bucket, with burst n and refill n per second, to each catalogue id, and **one shared bucket to all consumer ids** (≥ 60000). Only events whose effective level, after `SetLevel`, is `Warning` or below are limited; raising an id to `Error` removes its limit. `n = 0` disables limiting. **Pending:** the refill interval MUST be exact for every n in range; today it is 10⁷ / n ticks truncated, which refills up to about 100% too fast (n just above 5,000,000).
- **Summaries**: the first suppression in a period makes a summary due 10 s later. The hub runs no timer. A due summary is delivered immediately after the next enabled event of **any** id (one that some sink accepts by level and category, whether delivered or suppressed), as one `EventsSuppressed` (9001) per bucket with a non-zero count. A quiet period defers the summary until the next event, indefinitely if none comes: consumers that need a bounded delay emit their own periodic event (for example a heartbeat at `Debug` level with a sink that accepts it). The consumer bucket's summary has an empty `RelatedId`; a catalogue bucket's summary carries the suppressed id. A summary carries no trace id.
- **Suppressed counts**. **Today** each bucket's 64-byte line holds both `Due` and the suppressed count, so every thread emitting one suppressed id writes the same line. **Pending:** the bucket's line holds only `Due`, written on a successful acquire; each bucket's suppressed count is striped over min(`ProcessorCount`, 16) counters, each on its own 128-byte region, and summed (each taken with an atomic exchange to 0) when a summary is built. The total MUST be conserved: an increment that lands during the sweep is counted in this summary or the next. The summary schedule, `TryAcquire`, the refill arithmetic and every event's content are unchanged.
- **Isolation:** one flooding consumer id suppresses every other consumer event at `Warning` and below. A consumer that needs per-id isolation rate-limits in its own sink. Raising an id to `Error` removes its limit and so exposes every sink to flooding by that id.
- **Not an audit log**. Events are rate-limited diagnostics. A consumer MUST NOT base security decisions or audit records on whether an event was delivered; audit records come from the envelope's statuses and flags, in the consumer's own code. The package README says so (pending).
- **`RpcChannelEventSink`** (P6, §21):
  - copies each event into a pooled `RpcEventRecord` (a class with owned copies of method name and excerpt) and writes it to a bounded `Channel<RpcEventRecord>` (`DropOldest`, capacity 10,000);
  - consumers read asynchronously, log the record (for example through `ILogger` in their own code), and call `record.Return()`;
  - drops are counted.

  It is the recommended bridge to logging frameworks. It SHOULD avoid a single lock per write under contention, for example by one channel per stripe.
- **Emitting**: `bool RpcEventHub.Emit(in RpcEvent e)` accepts only consumer events: an id ≥ 60000, a category of exactly `Consumer`, and a defined level. It returns `true` only when at least one sink's `OnEvent` received the event and returned normally. It returns `false` when the event is invalid, no sink wants its level and category, every sink declined it at delivery, the rate limiter suppressed it, a sink emitted it while nested deeper than 2, the hub's `TimeProvider` threw, or every sink that took it threw. It never throws.
- **Trace ids:** delivered events are stamped with the current `Activity`'s trace id; 9001 carries none, and 9002 copies the faulted event's.
- **No logging dependency.** A sample `ILogger` adapter lives in the README and the samples, not in the package (G6).

### 13.4 Event catalogue

Ids are stable once 1.0 ships. Levels are defaults and can be overridden per id.

| Id | Name | Level | Category | When |
| --- | --- | --- | --- | --- |
| 1001 | `PayloadRejected` | Warning | Ingest | Envelope status ≠ `Success` |
| 1002 | `MessageRejected` | Information | Parse | Message status ≠ `Success`. It carries neither the method name nor the id. |
| 1003 | `SuspiciousInput` | Warning | Parse | A message carries any flag in `RpcFlagSets.Suspicious` |
| 1004 | `PayloadParsed` | Debug | Parse | After every parse: message count, bytes, duration. `Duration` is measured from the start of ingest (pending: today it covers the walk only and is 0 after an ingest failure). |
| 1005 | `IngestTimeout` | Warning | Ingest | `PayloadTimeout` |
| 1006 | `ResourceExhausted` | Warning | Resources | Budget refusal (`ResourceExhausted`, `ArenaExhausted`) |
| 2001 | `UnlistedMethod` | Information | Classification | A `Success` message whose method matched no descriptor (`Unlisted`); failed messages, `NotAnObject` items and messages without a method do not raise it (pending: the guard tests `Status`). In 0.1.0 every `Success` message raises it, because the registry is empty; consumers SHOULD demote it with `RpcEventHub.Builder.SetLevel` until P2. |
| 2002 | `MethodFoldVariant` | Warning | Classification | Fold-variant method name |
| 2003 | `UndecidedMessage` | Warning | Disposition | Undecided at merge time |
| 3001 | `RequestSent` | Debug | Transport | Upstream send started |
| 3002 | `ResponseReceived` | Debug | Transport | Upstream response parsed: status, bytes, duration |
| 3003 | `TransportFailed` | Error | Transport | Any non-`Success` transport status other than the ones below |
| 3004 | `UpstreamTimeout` | Warning | Transport | `Timeout` |
| 3005 | `ResponseTooLarge` | Warning | Transport | `ResponseTooLarge` |
| 3006 | `HttpStatusError` | Warning | Transport | Non-2xx |
| 4001 | `CorrelationFailed` | Error | Correlation | `Mismatch`, `Ambiguous`, `UnexpectedBody`, `RegistryMismatch` |
| 4002 | `UpstreamBatchRejected` | Warning | Correlation | Whole-batch rejection (F19) |
| 4003 | `UpstreamTruncated` | Warning | Correlation | -32002 or -32003 cut-off (F19); from P5 also entries the merger replaced with -32003 at the exchange cap, `Count` = entries replaced |
| 4004 | `LateResponse` | Information | Correlation | WebSocket response for a cancelled or timed-out call |
| 4005 | `ForwardFailed` | Warning | Correlation | Merger substituted an error for a forwarded message |
| 5001 | `WebSocketConnected` | Information | WebSocket | |
| 5002 | `WebSocketClosed` | Information | WebSocket | Close code and reason. The emitter raises it to Warning for an abnormal close (P7). |
| 5003 | `WebSocketReconnecting` | Warning | WebSocket | Attempt number and delay |
| 5004 | `MessageTooLarge` | Warning | WebSocket | Close 1009 on a server connection; on an upstream connection, an oversize message attributed to no call or subscription |
| 5005 | `BackpressureOverflow` | Warning | WebSocket | Queue overflow (inbound or outbound) |
| 5006 | `SubscriptionCreated` | Debug | Subscription | |
| 5007 | `SubscriptionLost` | Warning | Subscription | Reconnect, upstream error, an oversize notification, or an early-notification hold overflow |
| 5008 | `NotificationDropped` | Information | Subscription | Backpressure or interceptor drop |
| 5009 | `UnknownSubscription` | Warning | Subscription | Notification for an unregistered or tombstoned id |
| 5010 | `UnattributedError` | Warning | WebSocket | Upstream error frame with `id: null` |
| 5011 | `CallOutcomeUnknown` | Warning | WebSocket | Sent call failed by disconnect (`OutcomeUnknown`) |
| 6001 | `InterceptorFaulted` | Error | Pipeline | Exception attached |
| 6002 | `InterceptorTimedOut` | Warning | Pipeline | The stage deadline expired; handled by `FailurePolicy`, with the hook context invalidated |
| 6003 | `MessageRejectedByInterceptor` | Information | Pipeline | Disposition changed to `Reject` |
| 6004 | `ResponseMutated` | Debug | Pipeline | Response action other than `Continue` |
| 9001 | `EventsSuppressed` | Warning | Diagnostics | Rate-limit summary |
| 9002 | `EventSinkFaulted` | Error | Diagnostics | Sink exception |

### 13.5 Redaction and privacy in events

- Events never contain:
  - secrets or `Secret` params;
  - authorisation headers;
  - unredacted endpoint URIs (always passed through `RpcUriRedactor`);
  - unlisted method names (unless `IncludeUnlistedMethodNames`, which escapes and truncates them to 64 bytes);
  - the method of a failed message, under any option (§5.4);
  - payload content (unless `IncludeExcerpts`, P5, which goes through `RpcRedactor` and is capped by `MaxExcerptBytes`, default 512). Even with `IncludeExcerpts`, no excerpt is produced for a failed message: its `Range` may hold decoy bytes, such as a duplicate `method` (§5.4).
- `Exception` instances are attached as they are. Interceptor authors are responsible for what their exception messages contain.

### 13.6 Metrics and traces

- **Instruments** (names prefixed `ew.rpc.`; durations are histograms in seconds):
  - `ew.rpc.parse.duration`, `ew.rpc.parse.rejected{status}`;
  - `ew.rpc.client.duration{method,status}`, `ew.rpc.client.requests{method,status}`;
  - `ew.rpc.ws.connections`, `ew.rpc.ws.pending`, `ew.rpc.ws.subscriptions`, `ew.rpc.ws.dropped{reason}`;
  - `ew.rpc.events.suppressed`, `ew.rpc.events.sink_faults`;
  - `ew.rpc.pipeline.quarantined` (interceptor tasks still running after their stage deadline).
- **Tags:** the `method` tag holds registered names only (`unlisted` otherwise), using cached strings. Status tags use **pre-boxed** static objects, one per enum value, because enum-valued tags box on every update (F35). Ids are never tags. Instruments are checked with `Instrument.Enabled` before tags are built.
- **Activities:** one per upstream send (`rpc.system = "jsonrpc"`, `rpc.method` for registered names, `ew.rpc.exchange_id`). They are created only when there are listeners.

## 14. Transports

### 14.1 Common abstractions

```csharp
public interface IRpcTransport : IAsyncDisposable
{
    RpcIdAllocator Ids { get; }                               // the id space this transport owns (§11.4)
    ValueTask<RpcTransportResult> SendAsync(RpcOutboundRequest request, CancellationToken ct);
    ValueTask<RpcTransportStatus> SendStreamingAsync(RpcOutboundRequest request, Stream destination,
        RpcStreamCapture capture, CancellationToken ct);
}

public readonly struct RpcOutboundRequest
{
    public RpcOutboundBody Body { get; init; }             // owns the writer's bytes until the send completes
    public RpcExpectation Expectation { get; init; }
    public RpcEnvelope Request { get; init; }               // optional; enables request interceptors and descriptor-aware middleware
    public long ExchangeId { get; init; }
    public TimeSpan? Timeout { get; init; }
    public RpcBudgetScope? BudgetScope { get; init; }       // P5: charged alongside the pool (§5.5.3)
}

public readonly struct RpcTransportResult : IDisposable    // disposes Response
{
    public RpcTransportStatus Status { get; }
    public RpcEnvelope Response { get; }
    public RpcCorrelationStatus Correlation { get; }
    public int HttpStatus { get; }
    public RpcTimings Timings { get; }                      // first byte (≈ headers received) and total; per-request connect time is not observable
    public Exception? Error { get; }                        // inner failure for diagnostics; never thrown
}

public sealed class RpcEndpoint                              // a class, so no synthesised ToString exposes secrets
{
    public RpcEndpoint(Uri uri);
    public Uri Uri { get; }
    public IReadOnlyList<int> SecretPathSegmentIndexes { get; init; }    // path segments to redact, by index
    public IReadOnlyList<string> SecretPathSegmentValues { get; init; }  // path segments to redact, by literal value
    public IRpcRequestAuthenticator? Authenticator { get; init; }
    public override string ToString();                       // the RpcUriRedactor form only
}

public interface IRpcRequestAuthenticator
{
    ValueTask ApplyAsync(HttpRequestMessage request, CancellationToken ct);
    ValueTask ApplyAsync(ClientWebSocketOptions options, Uri uri, CancellationToken ct);
}

public readonly record struct RpcStreamCapture(int MaxCaptureBytes, IBufferWriter<byte> Destination);
```

`SendStreamingAsync` validates `RpcStreamCapture.MaxCaptureBytes` to 1 to 65,536 and returns `InvalidState` without sending for any other value (§14.5). `ToString` and string interpolation of an `RpcEndpoint` contain no secret (§14.4).

**Outbound body ownership**. The shape of `RpcOutboundBody` is settled in P6; these requirements bind it now:
- A body is created from a `PooledBufferWriter` and takes ownership of the writer's written bytes (pending: its segments) without copying them into one contiguous buffer.
- While the body owns them, the writer's mutating members (`GetSpan`, `GetMemory`, `Advance`, `Reset`) MUST throw `InvalidOperationException`, and the writer's `Dispose` is deferred until ownership ends; the caller cannot reset or reuse the writer meanwhile.
- Ownership ends only when every serialisation of the content has finished (including a resend by `SocketsHttpHandler` or a middleware retry) **and** the transport result and its response have been disposed, or when the body is disposed without being sent. The bytes are then returned to the pool exactly once.
- HTTP sends the body through an `HttpContent` (`RpcSegmentedContent`) that writes the segments in order to the request stream. WebSocket sends write them as the fragments of one message.
- The bytes are protected by ownership, never by a generation or version check, because an asynchronous socket write reads them after any check could run.

### 14.2 HTTP (`HttpRpcTransport`)

- **Invoker handling (critical, F29):**
  - The transport accepts an `HttpMessageHandler` (wrapped in a plain `HttpMessageInvoker`), an `HttpClient`, or `HttpRpcTransportOptions`.
  - **An `HttpClient` is always called as `SendAsync(request, HttpCompletionOption.ResponseHeadersRead, ct)`.** The base `HttpMessageInvoker.SendAsync(request, ct)` overload on an `HttpClient` reads the whole body before returning, which would bypass every size cap.
  - A test counts body reads made before `SendAsync` returns.
- **Construction:** one `RpcEndpoint` per instance. The options build a `SocketsHttpHandler` with:
  - `PooledConnectionLifetime` = 5 min;
  - `AllowAutoRedirect = false`;
  - `AutomaticDecompression = None`;
  - `MaxResponseHeadersLength` = 64 (the property is in **KiB**);
  - `ActivityHeadersPropagator = DistributedContextPropagator.CreateNoOutputPropagator()` unless `PropagateTraceContext` is set, so W3C trace context is not sent to third-party upstreams;
  - `EnableMultipleHttp2Connections = true`;
  - `MaxResponseDrainSize = 0` (F21);
  - HTTP/1.1-or-higher version policy, with an h2c option (`Version20` + `RequestVersionExact`).
- **Supplied handlers and clients** (P6). An `HttpClient` cannot be inspected, and a followed redirect resends custom headers and the body on 307 and 308 [U].
  - For a supplied handler, construction walks `DelegatingHandler.InnerHandler` to the primary handler. A `SocketsHttpHandler` or `HttpClientHandler` with `AllowAutoRedirect` or any automatic decompression on fails construction with `ArgumentException`, unless the caller passes `allowUnhardenedHandler: true`.
  - Accepting an `HttpClient` requires a parameter by which the consumer asserts that its handler is hardened.
  - After every send, `response.RequestMessage.RequestUri` MUST match the endpoint's scheme, host and port; otherwise the result is `InvalidResponse` and the body is not parsed. This detects a followed redirect but cannot stop a supplied client from having already resent the headers and body; the README says so.
- **Credentials**. An authenticator is applied only over `https` (or `wss`, §14.3) or to a loopback host, unless `AllowInsecureCredentials` (default `false`, on `HttpRpcTransportOptions` and `RpcWebSocketOptions`) is set; otherwise the send returns `InvalidState` before anything is sent. The library never sets a certificate-validation callback.
- **Timeouts** (against a malicious upstream as much as a slow one):
  - Every request has a deadline: `RpcOutboundRequest.Timeout`, or `HttpRpcTransportOptions.DefaultTimeout` (30 s), which cannot be infinite.
  - The response body is read under `MinResponseDataRateBytesPerSecond` (default 16 KiB/s after a 2 s grace period), so a trickled 32 MiB body cannot hold a buffer indefinitely.
  - Deadlines follow the ingest design (§5.6): one owned CTS and one `ITimer` per pooled slot, reset with `TryReset`; a cancelled CTS is replaced, never reused (F35), unless P6 records a reason for another design.
  - Caller tokens are linked through `UnsafeRegister`.
  - A consumer-supplied client's own `Timeout` is mapped to `Timeout`.
- **Request:**
  - The library creates, owns and disposes each `HttpRequestMessage` and its content. They are single-use, and `HttpClient` does not dispose request content.
  - POST with `RpcSegmentedContent` over the request's `RpcOutboundBody` (no copy; released when ownership ends, §14.1), `Content-Type: application/json` and `Accept: application/json`, then the authenticator.
- **Response:**
  - `ResponseHeadersRead`;
  - the size cap is checked against `Content-Length` and then progressively; on overrun `ResponseTooLarge`, disposed undrained;
  - non-2xx with an `application/json` body is parsed and reported as `HttpStatusError`, otherwise a bounded excerpt is captured;
  - a 2xx without `application/json` is `InvalidResponse` under the Strict response profile;
  - 204 or an empty body for notification-only plans is `Success`.
- **Failure mapping.** Exceptions come from `SendAsync` as `HttpRequestException`, and from body reads as `HttpIOException` (which carries `HttpRequestError`), `IOException` or `OperationCanceledException` (F29). All of them are caught. For cancellation, the transport checks which token fired: the caller's (`Cancelled`) or the deadline's (`Timeout`).

  | `HttpRequestError` | `RpcTransportStatus` |
  | --- | --- |
  | `NameResolutionError`, `ConnectionError`, `ProxyTunnelError` | `ConnectFailed` |
  | `SecureConnectionError` | `TlsFailed` |
  | `ResponseEnded` | `ResponseTruncated` |
  | `HttpProtocolError`, `InvalidResponse`, `VersionNegotiationError`, `ExtendedConnectNotSupported` | `InvalidResponse` |
  | `ConfigurationLimitExceeded` | `ResponseTooLarge` |
  | `UserAuthenticationError` | `AuthenticationFailed` |
  | `Unknown` | `ConnectFailed` |
| `IOException` without `HttpRequestError` while reading the body | `ResponseTruncated` |

- **Order of work in `SendAsync`:**
  1. request interceptors (if `Request` is set);
  2. middleware;
  3. send;
  4. parse;
  5. correlate;
  6. response interceptors;
  7. events.
- **No retries** (middleware may add them).
- **Secrets in runtime instrumentation:** .NET 10's own HTTP telemetry records URLs with path segments **unredacted**, and redacts only query strings (F34). Endpoint keys belong in headers (`IRpcRequestAuthenticator`). If a provider requires a key in the path, consumers MUST filter `System.Net.Http` activities and the `System.Net.Http` EventSource. The README documents this.

### 14.3 WebSocket

**`RpcWebSocketConnection`** is a message pump over any `System.Net.WebSockets.WebSocket`.
- **Receiving:**
  - **one reader loop**, using only the `Memory`-based `ReceiveAsync` overload (the `ArraySegment` overloads allocate);
  - each message is assembled into pooled memory capped at `MaxMessageBytes`. Defaults: **4 MiB on server connections** (the request limit) and **32 MiB on upstream client connections** (the response limit). Message assembly MUST fill payload chunks with the §5.10 geometry (pending), so a message above 64 KiB rents no array above 64 KiB and parses exactly as the same bytes would from a stream;
  - assembly is bounded in time and rate: `MaxMessageAssemblyTime` (default 30 s); the §5.6 average and sliding 2 s window rule with `MinDataRateBytesPerSecond` after the grace period, so a message that bursts and then stalls closes about 2 s after its last bytes (close 1008, buffer released); `MaxFragmentsPerMessage` (1,024; close 1009); at most 10 inbound control frames per second (close 1008). A stalled fragment cannot pin a buffer;
  - `WebSocketException` (including the runtime's own 1007 close on invalid UTF-8, F28) is caught and becomes `ConnectionClosed` with a reason. The library's own `Utf8.IsValid` check remains for `WebSocket` implementations that do not validate;
  - binary frames: geth accepts them, so `AcceptBinaryFrames` defaults to `true` on upstream client connections (the frame is treated as UTF-8 JSON) and `false` on server connections (close 1003);
  - each message is parsed with the configured direction and expectation.
- **Oversize upstream messages**: a message larger than `MaxMessageBytes` on an upstream client connection does **not** close the shared socket, which would fail every other client's calls and subscriptions. Instead:
  1. the rest of the message is drained without buffering;
  2. the library tokeniser reads the 4 KiB prefix. An id is taken only from a depth-1 `id` member of a root object, and only that call fails with `ResponseTooLarge`; a nested `"id"` inside `result` fails nothing;
  3. if the prefix shows a depth-1 `method` ending in `_subscription` and a `params.subscription` string, that subscription ends with `SubscriptionLost` (event 5007);
  4. if it shows such a `method` but no subscription id (for example because `result` comes first), every subscription on that upstream connection ends with `SubscriptionLost`;
  5. otherwise the message is counted (event 5004 `MessageTooLarge`) and feeds `UnattributedErrorThreshold`; the connection continues.

  A message is never silently dropped from a live subscription. On server connections, oversize closes with 1009.
- **Sending:**
  - **a single writer loop** drains a bounded outbound queue (`MaxOutboundQueueBytes`: 4 MiB on server connections, 16 MiB on upstream connections; §14.5), using the `ReadOnlyMemory` overloads. A contended `SemaphoreSlim` allocates, so it is not used. `CloseOutputAsync` goes through the same queue;
  - overflow follows `RpcBackpressurePolicy`: `Disconnect` (close **1013**, try again later), `TerminateSubscription` (default for relays: the slowest subscriptions end with `SubscriptionLost`, never silent gaps), or `DropNotifications` (explicit opt-in, documented to create gaps, for example lost `removed: true` log events);
  - **queue rules**: a single outbound message larger than `MaxOutboundQueueBytes` is accepted only into an empty queue. On a server connection, a response that cannot be queued closes the connection with 1013; it is never dropped silently. On an upstream connection, an outbound call that cannot be queued fails with `Backpressure`;
  - **all server connections**: `RpcWebSocketOptions.MaxTotalOutboundQueueBytes` (default 256 MiB) bounds the queued outbound bytes of every server connection created with those options; past it, the connection with the largest queue is closed with 1013. `MinEgressDataRateBytesPerSecond` (default 16 KiB/s after a 5 s grace, by the §5.6 window rule) applies to each server connection's queue; a queue that drains below it is closed with 1013.
- **Keep-alive:** `KeepAliveInterval` and `KeepAliveTimeout` apply only to sockets the library creates (`RpcWebSocketClient` and `WebSocket.CreateFromStream`), because accepted sockets expose no ping API (F28); their host configures keep-alive. The idle timeout is an application-level timer.
- **Compression:** `permessage-deflate` is off by default. If enabled, decompressed bytes count against `MaxMessageBytes`.
- **Close codes:** 1000 normal, 1001 disposal, 1003, 1007, 1008 policy, 1009, 1011 internal error, 1013 overload.

**`RpcWebSocketClient`** is the upstream side:
- **Connecting:** `ClientWebSocket.ConnectAsync(uri, HttpMessageInvoker, ct)` shares handler, proxy and TLS settings with HTTP. The authenticator sets headers through `ClientWebSocketOptions.SetRequestHeader` (for example an engine-API JWT) and runs again on every reconnect.
- **Calls:** `SendAsync(RpcOutboundRequest, CancellationToken)` implements `IRpcTransport` (`HttpStatus` is 0). `SendStreamingAsync` returns `NotSupported`. A plan built with `ForwardIdMode.Preserve` returns `InvalidState` without sending: the connection's id space is shared, so only HTTP may preserve ids (§11.4).
  - **Notifications sent as calls**: the forward builder sends every forwarded message as a call with an allocated id, notifications included, and the client discards their responses on arrival. geth answers each non-batch message in its own goroutine (F41), so responses cannot be attributed by order. A client's notification-only batch therefore never produces an unattributable error, and `UnattributedErrorThreshold` counts only errors the upstream emits on its own.
  - Pending calls are keyed by ids from the connection's `Ids` allocator. A collision with a pending id returns `InvalidState`.
  - Each completion uses a pooled slot with `ManualResetValueTaskSourceCore<T>` and **`RunContinuationsAsynchronously = true`**, so consumer continuations never run on the reader loop.
  - Each slot owns one deadline CTS, following the ingest design (§5.6). Caller-token registrations are disposed before the slot is reset, and a CTS that fired is replaced (F35).
- **Cancellation:** a cancelled or timed-out call is removed from the table, and its late response is dropped (event `LateResponse`).
- **Limits and failure:** `MaxPendingCalls` (default 1,024; excess gives `Backpressure`) and, from P7 with a budget scope, `MaxPendingCallsPerTenant` (default 64; excess gives `Backpressure`) (§14.5).
  - On disconnect, calls never sent fail with `ConnectionClosed`, and calls already sent fail with **`OutcomeUnknown`**: the node may have executed them, so only idempotent methods may be retried.
  - An error frame with `id: null` cannot be attributed to a call. It is counted (event `UnattributedError`) and never fails an arbitrary call. `UnattributedErrorThreshold` (default 10 per minute) resets the connection.
- **Subscriptions:** `SubscribeAsync(…)` registers subscription id → (`RpcSubscriptionInfo`, sink) in `RpcSubscriptionRegistry`. **Registration happens synchronously in the reader loop**, as the subscribe response is processed and before the next frame is read. geth activates notifications immediately after writing the response (F32).
  - **Early notifications**: notifications for ids not yet registered are held while a subscribe call is pending; some nodes may send them before the response [U]. The hold keeps raw bytes, parsed only once routed, and is capped per upstream connection at 64 messages, 1 MiB in total, 64 KiB per message (raw) and 2 s. If the hold passes any of these caps, every subscription whose subscribe call was pending at the overflow ends with `SubscriptionLost` as soon as it registers. Held notifications are released only to the subscribe call whose response names that id, and only if they arrived after that call was sent. Notifications that match no pending call are dropped and counted (`UnknownSubscription`) and never routed to any sink.
  - **Upstream id reuse**: after an unsubscribe, the `(connection, upstream id)` key is tombstoned until the unsubscribe response is processed. Notifications for a tombstoned key are dropped and counted (5009).
  - Sinks are bounded channels or callbacks; overflow follows the backpressure policy.
  - `MaxSubscriptions` (4,096 per upstream connection) and, with a budget scope, `MaxSubscriptionsPerTenant` (256) apply; excess gives -32005. Disposal unsubscribes.
- **Reconnect:** optional, with exponential backoff and jitter. Subscriptions are **not** re-established silently; each one gets `SubscriptionLost`.

**`RpcWebSocketServerConnection`** is the client-facing side, for relays:
- **Receiving:** `ReceiveAsync(CancellationToken)` returns the next inbound request envelope (pull model, no allocation), after request interceptors have run.
- **Sending:** `SendAsync(RpcOutboundBody)` writes responses produced by the writers or the merger, taking ownership of their bytes (§14.1). `SendNotificationAsync(…)` relays a notification through `RpcSubscriptionMap` and the notification interceptors.
- **Subscription mapping** (`RpcSubscriptionMap`, per client connection):
  - **ids:** client-facing subscription ids come from a cryptographic RNG (128 bits, quantity-shaped), so they are unguessable and scoped to the connection (F27). They are never reused within a connection while notifications may still be in flight;
  - **subscribe responses:** the upstream id is rewritten to the client id;
  - **unsubscribe:** `*_unsubscribe` params are translated from client id to upstream id. **Only ids owned by the calling connection are accepted**, because geth's unsubscribe is connection-scoped and a shared upstream socket would otherwise let one client cancel another's subscription (F32);
  - **keys:** the map is keyed by `(upstream connection, upstream id)`, because non-geth nodes may issue small or sequential ids that collide across sockets [U];
  - **notifications:** `params.subscription` is rewritten on relay;
  - **limits:** `MaxSubscriptions` (128 per client connection) and, with a budget scope, `MaxSubscriptionsPerTenant` (256) apply; excess gives -32005 (§14.5). Upstream subscriptions are cleaned up when the client disconnects;
  - **fan-out** (MAY): a relay MAY share one reference-counted upstream subscription among client subscriptions with the same kind and byte-identical canonical params on one upstream connection. Each client keeps its own interceptors, map entry and backpressure. The caps above apply either way.
- **Filter mapping:** `RpcFilterMap` is transport-independent (§11.9); relays use the same map as HTTP proxies.

### 14.4 Credentials

Authorisation headers and endpoint secrets never reach events, telemetry, exceptions created by the library, or `ToString()`. `RpcUriRedactor` removes user-info and query values, and replaces every path segment whose index is in `RpcEndpoint.SecretPathSegmentIndexes` or whose value is in `RpcEndpoint.SecretPathSegmentValues` (one list of strings carried both before). `RpcEndpoint.ToString()` returns the redacted form. Credentials travel only over TLS or to loopback unless `AllowInsecureCredentials` is set (§14.2).

### 14.5 Limits and defaults

These are library defaults: per-request or per-connection resource caps whose fixed values do not depend on the host's memory, unlike the pool budget `MaxOutstandingBytes`. The "geth v1.17.10" column says whether a row mirrors geth, has no geth counterpart, or is stricter. The library's own limit errors use the EIP-1474 codes -32005 "limit exceeded" and -32003 "response too large" (§11.8).

| Limit | Owner | Default | On excess | geth v1.17.10 | Phase |
| --- | --- | --- | --- | --- | --- |
| `MaxUpstreamBatch` | `RpcForwardOptions` | `Request.Limits.MaxBatchItems` (100) | Further plans | Stricter (geth: 1,000 items, F15) | P5 |
| `MaxExchangeResponseBytes` | `RpcForwardOptions` | 32 MiB (`Response.Limits.MaxPayloadBytes`; at least 64 KiB) | -32003 tail (§11.4, §11.5) | Looser than geth's 25 MB batch-response cap; the same -32003 semantics (F19) | P5 |
| `MaxUndrainedOutputBytes`; drain minimum rate | `RpcForwardOptions`; `DrainToAsync` | 1 MiB; 16 KiB/s after 5 s | Drain first; abort with every segment returned (§5.9) | No counterpart | P5 |
| `MaxDuplicateKeyStorageBytes` | `RpcParserLimits` | 16 MiB request (from P3), 32 MiB response | `ArenaExhausted` | No counterpart | P3, P5 |
| Interceptor deadline | `RpcInterceptorOptions.Timeout` | 5 s per exchange stage | `FailurePolicy` (`FailClosed` by default); hook context invalidated; quarantine (§12.6) | No counterpart | P5 |
| `RpcStreamCapture.MaxCaptureBytes` | `RpcStreamCapture` | Validated 1 to 65,536 | `InvalidState`, nothing sent (§14.1) | No counterpart | P6 |
| `MaxPendingCalls` | Upstream client | 1,024 | `Backpressure` | No counterpart | P7 |
| `MaxSubscriptions` | Per client connection / per upstream connection | 128 / 4,096 | -32005 | Stricter (geth has no subscription cap) | P7 |
| `MaxPendingCallsPerTenant`, `MaxSubscriptionsPerTenant` | Budget scope | 64, 256 | `Backpressure`, -32005 | No counterpart | P7 |
| `MaxFilters` (`RpcFilterMap`) | Map; per tenant | 10,000; 64 | -32005 | No counterpart (geth expires filters after 5 min, F42) | P5 |
| Early-notification hold | Per upstream connection | 64 messages, 1 MiB in total, each ≤ 64 KiB raw, 2 s | `SubscriptionLost` for the pending subscriptions (§14.3) | No counterpart | P7 |
| `MaxMessageBytes` | Server / upstream connection | 4 MiB / 32 MiB | Close 1009 / the oversize rules of §14.3 | Upstream mirrors the 32 MiB read limit (F42) | P7 |
| `MaxFragmentsPerMessage` | Every connection | 1,024 | Close 1009 | No counterpart | P7 |
| Inbound control frames | Every connection | 10 per second | Close 1008 | No counterpart | P7 |
| Message assembly rate | Every connection | §5.6 average and window rule with `MinDataRateBytesPerSecond` after the grace, plus `MaxMessageAssemblyTime` 30 s | Close 1008, buffer released | No counterpart | P7 |
| `MaxOutboundQueueBytes` | Server / upstream connection | 4 MiB / 16 MiB | §14.3 queue rules | No counterpart | P7 |
| `MaxTotalOutboundQueueBytes` | Server options | 256 MiB | Close the largest queue, 1013 | No counterpart | P7 |
| `MinEgressDataRateBytesPerSecond` | Server connection | 16 KiB/s, 5 s grace | Close 1013 | No counterpart | P7 |
| `UnattributedErrorThreshold` | Upstream client | 10 per minute (unchanged) | Reset | No counterpart | P7 |

## 15. Security model

### 15.1 Adversaries

1. **A malicious client:** parser differentials (making the library inspect one request while the node executes another), denial of service (CPU, memory, connections), request smuggling and desynchronisation, slow bodies, log flooding.
2. **A malicious or compromised upstream:** oversized or deep responses, malformed data, injected or replayed ids, decompression bombs, unsolicited notifications.
3. **A co-tenant in the same process:** pooled-memory reads, stale handles, buffers released by another tenant's code paths.
4. **Untrusted consumer extensions are out of scope.** Interceptors, sinks, supplied pools, streams and clocks run with full trust; their faults are contained where §5.5.6, §12.6 and §13.3 say, and are never treated as input.
5. **A network attacker on the upstream link:** reads credentials sent in clear, or redirects a request (mitigated by §14.2).
6. **A co-tenant competing for shared limits:** the budget B, event buckets, an upstream socket's pending calls and subscriptions, filter ids (mitigated by §5.5.3).
7. **A tenant who controls on-chain content:** large logs and traces that reach the oversize paths of relays and proxies (mitigated by §14.3).

### 15.2 Threats and mitigations

**Parser differentials**

| Threat | Mitigation |
| --- | --- |
| Key and method differentials | §6.3 (complete fold set, F9), I5 to I8, canonical forwarding, `RawForwardingUnsafe`, differential job (§17.4) |
| Decoy members: a duplicate `method` or `params` the node resolves differently | Failed messages are stored cleared and expose nothing; `AllMessagesSucceeded` gates raw forwarding (§15.3 rule 2) |
| Isolated failed batch items forwarded raw with the payload | Raw forwarding requires `AllMessagesSucceeded` (§6.5, rule 2); re-framing (rule 4) |
| Node-version drift | Version-independent invariants. Dialects track latest releases and record what they were verified against. |
| Trailing data, BOM, batch oddities | I3, profiles, §6.7. A forwarded body keeps any BOM (`GetPayload`, §7.2). geth rejects a leading BOM for the whole frame (F43); other nodes are open [U]. |
| Escaped `jsonrpc` accepted in `Strict` without a flag | Not a geth differential: geth unescapes `jsonrpc` before comparing (F43). Open for other nodes [U]; the geth differential pins it |
| Raw forwarding of messages the library did not fully inspect | One safety floor in raw and canonical mode: raw mode refuses `RawForwardingUnsafe(d)`, both modes refuse `InspectionIncomplete` except accepted `OpaqueParams`; no fallback to the other mode (§11.4) |
| Escaped methods or values forwarded raw to an unverified node | `MethodEscaped` and `EscapedValue` in `RawForwardingUnsafe(Unknown)` (pending, §6.6) |
| Duplicate envelope members in a response the client resolves differently | `DuplicateMember` in every response profile (§10.1) |
| Subscription namespace confusion (`_subscribe`, `debug_eth_subscribe`) | The `strings.Cut` namespace rule (§8.2) |
| Upstream id forms that alias a plan entry (`"5"`, `5.0`) | Exact plan-id matching (§10.3) |
| Unknown or removed methods treated as safe | Prefix-rule descriptors; `Unlisted`; unknown never `Low` |
| Lenient value decoding | `EvmGrammar`; `Invalid` ≠ `Absent` |
| Hidden structure (nested calls, overrides) | Deep validation (§9.4); enumerators; `OpaqueParams` |
| Canonicalisation repairing requests the node would reject | Canonicaliser preserve/repair/refuse table (§11.6) |
| Double-decoding confusion (typed data, raw transactions) | Inner invariants, wrapper validation |
| Pending: a parse that depends on where payload-chunk boundaries fall | One clamped index function (§5.10.1); invariants S1 to S7; tests at every split, fuzzing and the geth differential with chunked inputs (§17.1) |
| Pending: guard desynchronisation (the bytes inspected differ from the bytes forwarded), or guard bytes counted twice as payload | Each source byte read once; guards copied from the library's own copy (S1, §5.10.3); byte counts, limits and offsets are logical, never per payload chunk (§5.10.7); tests at k·O + G ± 1 |

**Denial of service**

| Threat | Mitigation |
| --- | --- |
| CPU DoS | Linear walk, limits, probe-bounded lookup, seeded hashing (Marvin and the probe-chain cap above 64 members, §6.3), hashed map de-duplication, `EvmLimits`, typed-data work budget |
| CPU in sender recovery and typed-data hashing | `MaxSignatureRecoveriesPerPayload` (512 recoveries, 15 to 51 ms per payload at 30 to 100 µs each [U]); typed-data work units per document and per payload, cached `typeHash` (§9.10, §9.11) |
| Duplicate-key storage amplified by an upstream (deep objects of many short keys) | `MaxDuplicateKeyStorageBytes` 32 MiB per response parse (§6.3) |
| One tenant exhausts B or a shared upstream socket (adversary 6) | `RpcBudgetScope`, the small-body reserve and the per-tenant P7 caps (§5.5.3, §14.5). Without a scope there is no per-tenant fairness: one tenant can exhaust B, an event bucket or a shared upstream connection's pending calls |
| Response amplification: a small request whose upstream answers are large | `MaxExchangeResponseBytes`, incremental merge with one live upstream response, the output cap (§11.4, §11.5); E ≈ 171 MiB per exchange (§5.8) |
| Slow egress: a client that reads the response slowly | `MaxUndrainedOutputBytes`, `DrainToAsync` minimum rate 16 KiB/s after 5 s; WebSocket egress rate and total queue cap (§5.9, §14.3) |
| Header-only requests pinning rents (HTTP/2 streams) | Pre-data rent cap of 16 KiB (pending, §5.10.7); host stream limits (§5.11) |
| Count-bounded buffers holding large messages | A byte cap on every hold and queue (§14.5) |
| A non-cooperative interceptor holding an exchange, or writing after its deadline | One deadline per stage; `FailurePolicy` without waiting (fail closed by default); the hook context invalidated, so late writes change nothing; quarantine (§12.6) |
| Exception-cost DoS | Non-throwing tokeniser (R1); gate (§18) |
| Memory DoS: many concurrent large bodies | `MaxOutstandingBytes` (SHOULD be set, §5.8); host concurrency limits; limits per payload |
| Memory an adversary can pin: retention driven to its peak and kept | The §5.8 bound, the only guarantee; pool scope (§5.5.5); the Pending segmented payloads lower the per-body cost (§5.10.11) |
| Slow bodies | Mandatory deadline, average and sliding-window data rate (§5.6) |
| A body stream that ignores cancellation | Deadline completion with quarantine; Pending (§5.6): prompt abandonment on caller cancellation |
| Declared-length DoS (a false `Content-Length`) | A declared length above the limit is refused before any rent; the first rent is capped (§5.6; pending: 16 KiB before the first data byte) |
| `Content-Length` mismatch (more bytes than declared): smuggling or desynchronisation | `PayloadTooLong`; -32600 / 400; the host MUST close the connection (§5.9) |
| Log flooding | Event rate limiting (§13.3) |
| Log flooding through one consumer id; withheld suppression counts | Shared consumer bucket documented; events are diagnostics and never an audit log, so audit records come from statuses and flags; a summary is delivered with the next enabled event, and a quiet period defers it |
| Node CPU and memory exhaustion through custom JavaScript tracers, long trace timeouts, unbounded struct-logger output or chain overrides | `CustomTracer`, `TraceTimeoutOverride`, `TraceOutputUnbounded`, `TraceChainOverride` (§9.4) |
| One oversized upstream message tearing down a shared WebSocket | Drain; fail only the call named by a depth-1 `id`; end the affected subscriptions with `SubscriptionLost` (§14.3) |
| On-chain content reaching oversize paths (adversary 7) | Oversize notifications end their subscription, or every subscription on the connection, with `SubscriptionLost`; never a silent gap (§14.3) |
| Notification-only batches tripping the unattributed-error reset | Notifications sent as calls upstream (F41) |
| Upstream slow bodies | Mandatory deadline; minimum response data rate (§14.2) |
| Decompression bombs | Off by default; counted when on |
| Offset overflow | `MaxPayloadBytes + MaxArenaBytes < 2³⁰` (§5.2) |

**Co-tenant and lifetime**

| Threat | Mitigation |
| --- | --- |
| Pooled-memory disclosure | Clearing on return, logical-length slicing, generation handles, poisoning in Debug and tests (§5.3, §5.5.4) |
| A consumer finaliser causing the state's finaliser to release another tenant's buffers | Lease, weak-reference resurrection rule, rule 10 (§5.3.3) |
| A double return giving one array to two tenants | Lease for states; detach-before-return on every release path (§5.5.6) |
| A stream writing into a buffer after it was returned | Quarantine until the late read completes or the finaliser runs (§5.6) |
| Consumer code re-entered inside its own `Cancel()` | Pending: cancellation and deadline completions dispatched to the thread pool; until then §5.9 |
| Response injection and replay | Exactly-once correlation, library ids, shape checks, registry check |
| Subscription hijacking across relay clients | Cryptographic, connection-scoped client subscription ids; ownership checks on unsubscribe; upstream-scoped keys (§14.3) |
| Filter hijacking across tenants (geth filters are node-global) | `RpcFilterMap`; `TenantBoundId`; §15.3 rule 13 |
| Outbound body memory reused while an asynchronous send still reads it | The outbound body owns its bytes until the send completes (§14.1) |
| Bytes written into a writer span but never advanced, left in a pooled segment | The writer clears every handed-out byte (pending, §5.5.4) |
| Cross-delivery after an upstream subscription id is reused | Tombstoned keys until the unsubscribe response (§14.3) |
| A late interceptor read of a recycled state | The envelope's release waits for the interceptor's task (§12.6) |

**Disclosure and signing**

| Threat | Mitigation |
| --- | --- |
| Prefix-matched methods passing as classified | Every prefix rule carries `Unlisted` and `OpaqueParams` (§8.2) |
| Typed-data facts not covered by the signature | Domain binding (§9.11) |
| Trace context leaking to third-party upstreams | Propagation off by default (§14.2) |
| Upstream network attacker (adversary 5): credentials in clear, followed redirects | Credentials only over TLS or loopback; certificate validation never relaxed; handler hardening checks and redirect detection (§14.2) |
| Endpoint secrets in `ToString` or interpolation | `RpcEndpoint` is a class whose `ToString` is redacted (§14.4) |
| Secret leakage | `Secret` kinds, redaction in events and logs, URI redaction, tag rules |
| Structure injection through error messages or injected JSON | Escaping in writers; validation of injected JSON (§7.2) |
| Blind signing and phishing | Typed-data recognisers, precision flag, sign-payload info |

### 15.3 Flag sets and consumer contract

| Set | Flags | Meaning |
| --- | --- | --- |
| `RpcFlagSets.InspectionIncomplete` | `ParamsNotExtracted`, `OpaqueParams`, `OpaqueFoldDuplicate`, `ExtraParams`, `MissingParams`, `ParamsScalar`, `GrammarLenient`, `TypedDataLegacy`, `TypedDataDomainPrimary`, `WebSocketOnlyOverHttp` | The library could not interpret everything a node would act on |
| `RpcFlagSets.RawForwardingUnsafe` | `KeyFoldVariant`, `UnknownKeys`, `UnknownMembers`; pending, also `MethodEscaped` and `EscapedValue`. The `RawForwardingUnsafe(RpcDialect)` overload omits `KeyFoldVariant`, `MethodEscaped` and `EscapedValue` for `Geth` | Raw bytes may be read differently by some node; canonical forwarding is safe |
| `RpcFlagSets.Suspicious` | `MethodEscaped`, `MethodFoldVariant`, `MethodNotAscii`, `HexPrefixUpper`, `DuplicateIdInBatch`, `JsonRpcInvalid`, `TypedDataExtraMessageFields`, `TypedDataImpreciseNumber`, `TypedDataNoChainId`, `TypedDataNoVerifyingContract`, `AuthorizationAnyChain` | Legitimate clients rarely produce these, and several indicate phishing or replay risk |
| `RpcFlagSets.ResourceIntensive` | `CustomTracer`, `TraceTimeoutOverride`; from P3 `TraceOutputUnbounded` and `TraceChainOverride` | Requests that can consume large node resources |
| `RpcFlagSets.TenantSensitive` | `TenantBoundId` | Requests addressing node-global state by id |

`RpcFlagSets` sets are static masks. The set for a dialect is obtained from an overload that takes the dialect.

**Consumer contract.** This table is the single numbered source of the contract. Rules 1 to 10 are the package README's rules 1 to 10, in the same order and with the same numbers; code, the README and the guides cite these numbers. Each rule binds the consumer. "Ships" says where the rule first applies.

| # | Rule | Ships |
| --- | --- | --- |
| 1 | Consumers MUST forward only messages whose `Status` is `Success`, from payloads whose status is `Success`, and MUST NOT forward a failed message's bytes. | 0.1.0 |
| 2 | Consumers MUST forward a payload's bytes as received (raw, from `GetPayload`) only when `AllMessagesSucceeded` is true (for the synchronous overloads: the payload status and every message status are `Success`), no message carries a flag in `RpcFlagSets.RawForwardingUnsafe(dialect)` for the `Dialect` of the parser options used, and rules 3, 6 and 7 hold for every message. The bytes include any byte-order mark. | 0.1.0 |
| 3 | Consumers MUST reject every message that carries a `RawForwardingUnsafe` flag, until canonical forwarding exists. | 0.1.0; relaxed from P5 for messages the forward builder sends in `Canonical` mode |
| 4 | To drop failed items, consumers MUST re-frame: build a new body from the `Range` slices of the remaining `Success` messages (one object, or an array for a batch), and answer the others themselves; or reject the payload. Re-framing never makes a flagged message safe. | 0.1.0; the merger replaces it from P5 |
| 5 | `RpcErrorWriter.TryWriteRejection` returning `rejected == false` means a valid message survives, not that the payload is safe to forward raw; consumers MUST still apply rules 2 to 4. | 0.1.0 |
| 6 | Consumers MUST reject messages whose `MethodFlags` contain `Unlisted` unless their own policy allows the method explicitly. That covers every prefix match and every unmatched method; in 0.1.0 every method is unlisted. | 0.1.0 |
| 7 | Consumers MUST reject, or handle specially, messages with any flag in `RpcFlagSets.InspectionIncomplete`. Until P2 and P3 classify methods and extract params, every message carries `OpaqueParams`: a 0.1.0 consumer MAY accept `OpaqueParams` only for methods on its own exact allowlist (rule 6), and MUST reject every other `InspectionIncomplete` flag. From P3 a consumer MUST NOT accept `OpaqueParams` for a method whose params the registry extracts. | 0.1.0 |
| 8 | Consumers MUST compare flags and enum values for equality, and MUST NOT rely on enum order. | 0.1.0 |
| 9 | Consumers MUST keep a borrowed payload unmodified until the envelope is disposed, and (from P6) MUST keep request envelopes alive until their sends complete. | 0.1.0 (borrowed payloads); sends from P6 |
| 10 | Consumers MUST dispose envelopes from ordinary code, never from a finaliser or from work a finaliser starts (§5.3.3). | 0.1.0 (README since `2d9fb2a`) |
| 11 | Wherever a decision depends on these values, consumers MUST treat only the following as non-deny: `RpcFactStatus.Present`, and, where their policy defines a meaning, `Absent`, `Null` and `NotApplicable`; `EvmRawTransactionStatus.Success`; a successful typed-data `TryRead` and validation. Every other value is deny, including values added in later versions (for example `RpcFactStatus.LimitExceeded`, `Invalid`, `NotComputed`, `EvmRawTransactionStatus.UnsupportedType`). Typed data that is not a recognised permit is not denied for that reason alone. | From P3 (facts, raw transactions) and P4 (typed data); README from `spec-alignment-fixes` |
| 12 | Consumers MUST treat `Undecided` as a bug: decide every message explicitly, or let interceptors decide. | From P5 |
| 13 | In multi-tenant deployments, consumers MUST route `TenantSensitive` messages through `RpcFilterMap` and `RpcSubscriptionMap`, or reject them. Until `RpcFilterMap` exists, they MUST reject them. Before P2 the flag is not set, so a multi-tenant consumer MUST NOT allowlist filter methods. | Flag from P2; `RpcFilterMap` from P5 (§11.9); `RpcSubscriptionMap` from P7; README from `spec-alignment-fixes` |
| 14 | A consumer decision MUST NOT depend on `RpcByteSegments.TryGetSpan` succeeding: on `false`, read the segments or deny. | Pending |
| 15 | After `PayloadTooLong`, the host MUST close the connection after sending the error response (or without one) and MUST NOT read another request from it (§5.9). | Once `spec-alignment-fixes` lands |

**README numbering.** Today the package README lists rules 1 to 10 only. **Pending:** the README carries the full list of this table (rules 1 to 15), with the same numbers and texts and each rule's "Ships" note, rule 11 as the allow list above and rule 13 as above, so the specification and the README share one numbering; a rule added here is added to the README in the same change.

**Forwarding before P5**. Until the forward builder and canonicaliser ship in P5, rules 2 to 5 are the forwarding rules; the canonicaliser (§11.6) replaces re-framing from P5. A `Compatible` or `Permissive` batch forwarded raw would carry its failed items to the node, which is why rule 2 requires `AllMessagesSucceeded`.

**Pending:** rule 2's bytes and rule 4's slices become `RpcByteSegments`; consumers write the segments in order (§16.5 migration notes).

### 15.4 Fail-closed coverage

Every failure path ends in a defined, closed outcome. Tests MUST cover each row (§17). Rows marked with a phase or a pending package apply from then.

| Failure | Outcome |
| --- | --- |
| Malformed, over-limit or ambiguous input | A status (§6.8); no exception (G5); a failed message exposes nothing |
| Ingest fault, abort, timeout | `PayloadAborted`, `PayloadTimeout` (§5.6); every buffer returned or quarantined |
| Budget refusal | `ResourceExhausted` or `ArenaExhausted`, a `default` envelope where §5.5.3 says; nothing leaked |
| Pool miss | One allocation, never a failure (§5.5.6) |
| Supplied pool, stream or clock throws | Propagates or is contained as §5.5.6, §5.6 and §13.3 say; the budget settles exactly once |
| Concurrent or double dispose, finaliser, resurrection | One release per lease; never pooled after finalisation (§5.3) |
| Stale handle | `ObjectDisposedException`; by-value members never return recycled data (§5.3.2) |
| Interceptor or sink fault | Contained (§12.6, §13.3); `FailClosed` by default |
| Pending: a value not contiguous where a span is needed | The site's "too long" status; the bytes are never read (§5.10.4) |
| Pending: payload-chunk rent fails part-way | `ResourceExhausted`, `default` envelope, every payload chunk returned once (§5.10.6, §5.10.7) |
| Anything the library cannot interpret but a node would act on | A flag in `InspectionIncomplete` (rule 7) |
| Exchange response cap reached (P5) | Remaining entries -32003 with their ids; no further plan sent; event 4003; every response envelope disposed |
| Forward-builder refusal (P5) | `NotCanonicalisable`, event `ForwardFailed`; never forwarded in the other mode |
| Recovery budget passed (P3) | `RpcFactStatus.LimitExceeded`; deny under rule 11 |
| Early-notification hold overflow, oversize notification (P7) | `SubscriptionLost` for the affected subscriptions; never a silent gap |
| Duplicate-key storage cap or probe-chain cap (P3, P5) | `ArenaExhausted`, or `TooManyMembers` / `NestedLimitExceeded`; nothing leaked; the budget settled once |
| Interceptor deadline (P5) | Under `FailClosed` (the default) the stage fails closed (-32603) without awaiting the interceptor; under `Ignore` it continues without the interceptor's result; under both, the hook context is invalidated; the request envelope's release is deferred until the interceptor's task completes |
| `DrainToAsync` rate breach, destination fault or cancellation (P5) | Every remaining segment returned exactly once; the `RpcDrainStatus` reported; `OutstandingBytes` back to its value before the call once the merge is released |
| Pre-data rent cap (pending) | ≤ 16 KiB held before the first data byte; outcomes as §5.6 |
| Filter-method message with no budget scope on a multi-tenant `RpcFilterMap` (P5) | -32005, event `ForwardFailed`; never routed to a shared tenant (§11.9) |
| Interceptor write after its deadline (P5) | `ObjectDisposedException` in the interceptor's task; no disposition, response action or exchange item changes, under every `FailurePolicy` |
| Supplied HTTP handler not hardened (P6) | Construction throws `ArgumentException` unless `allowUnhardenedHandler`; a redirected response gives `InvalidResponse`, body unparsed |

## 16. Build, packaging and release

### 16.1 Repository layout

```text
/Directory.Build.props   /Directory.Packages.props   /global.json (10.0.x, rollForward latestFeature)   /.editorconfig
/README.md                                      repository README, for contributors
/src/EccentricWare.Web3.RPC/
/src/EccentricWare.Web3.RPC/README.md          package README (nuget.org): status, usage, consumer contract (§15.3)
/test/EccentricWare.Web3.RPC.Tests/            MSTest 4
/test/EccentricWare.Web3.RPC.FuzzTests/        SharpFuzz harnesses (Linux CI only; not packed)
/test/EccentricWare.Web3.RPC.AotSmoke/         PublishAot console app; warnings as errors
/test/EccentricWare.Web3.RPC.ConsumerSmoke/    references the packed .nupkg; G6 deps.json check
/test/corpus/                                  differential and fuzz seed corpus
/test/geth-differential/                       geth v1.17.10 envelope excerpts (LGPL-3.0, modification notices) and the Go driver (pending; never packed)
/bench/EccentricWare.Web3.RPC.Benchmarks/     BenchmarkDotNet suites (tokeniser, parser, events, pools, baselines; not packed)
/samples/                                      ILogger event-sink adapter, proxy sample (not packed; P8, §21)
/scripts/pack.sh   /scripts/publish.sh   /scripts/fuzz.sh   /scripts/replay-fuzz-seeds.sh   /scripts/geth-differential.sh (pending)
/.github/workflows/ci.yml   /.github/workflows/release.yml
```

The older reference projects were removed from `EccentricWare.Web3.RPC.slnx` in P0.

`docs/` holds this specification, the user guides, the maintenance documentation and the benchmark baselines, and is tracked and published. Code keeps its `§` references and cites no document outside the repository.

### 16.2 Build settings

- **`Directory.Build.props`:**
  - `Nullable`, `LangVersion` latest;
  - `TreatWarningsAsErrors`, `AnalysisLevel` latest-recommended, `EnforceCodeStyleInBuild`;
  - `Deterministic`, with `ContinuousIntegrationBuild` set when `CI=true`. `scripts/pack.sh` always sets it, so a local pack gives the same DLL and PDB as CI, with source paths mapped to `/_/`;
  - `Version` set per phase (§16.5): 0.0.1 at P0, 0.1.0 at P1 (the first publish). `release.yml` requires the `v*` tag to equal it.
- **Library project:**
  - `IsAotCompatible`;
  - `GenerateDocumentationFile` (CS1591 is an error);
  - `AllowUnsafeBlocks` (for `[SkipLocalsInit]`);
  - `InternalsVisibleTo` for the tests, the fuzz tests and the benchmarks;
  - `Microsoft.CodeAnalysis.PublicApiAnalyzers` with `PublicAPI.Shipped.txt` and `PublicAPI.Unshipped.txt`.

### 16.3 Package metadata

| Property | Value |
| --- | --- |
| `PackageId` | `EccentricWare.Web3.RPC` |
| `Version` | Per phase (§16.5): `0.0.1` at P0, `0.1.0` at P1 (the first publish) |
| `Authors` / `Company` | `EccentricBlock` / `EccentricWare` |
| `Description` | Allocation-free JSON-RPC 2.0 request codec for EVM nodes: fail-closed parsing of untrusted input, limits, error writers and an event hub. It names only what the package contains; the pipeline and transports are added to it when they ship (P5 onwards). |
| `PackageTags` | `ethereum;evm;json-rpc;web3;rpc;firewall` (`websocket` is added when the transports ship) |
| `PackageReadmeFile` | `README.md`, packed from `src/EccentricWare.Web3.RPC/README.md` (§16.1) |
| Licence | `PackageLicenseFile` = `LICENSE` (GPL-3.0). No SPDX expression, because `-only` versus `-or-later` is not stated by the file. |
| `RepositoryUrl`, `PackageProjectUrl` | `https://github.com/EccentricBlock/EccentricWare.Web3.RPC`, with `RepositoryType` git, `PublishRepositoryUrl`, and SourceLink |
| Symbols | `IncludeSymbols`, `snupkg`, `EmbedUntrackedSources` |
| Validation | `EnablePackageValidation`; `PackageValidationBaselineVersion` is set to the previous published version when the first release after 0.1.0 is prepared |

### 16.4 Scripts and workflows

- **`scripts/pack.sh`:** restore, build, test, `dotnet pack src/EccentricWare.Web3.RPC -c Release -o artifacts/packages`, always with `ContinuousIntegrationBuild=true`.
- **`scripts/publish.sh`:**
  - requires `NUGET_API_KEY` **and** `--confirm <version>`, which must match the `.nupkg`; otherwise it does a dry run. In `release.yml` the key is the short-lived one that `NuGet/login` returns (nuget.org Trusted Publishing); no long-lived key is stored;
  - runs a README gate that refuses a package whose README still holds the consumer-contract placeholder;
  - runs `dotnet nuget push … --source https://api.nuget.org/v3/index.json` without `--skip-duplicate`, so re-releasing an existing version fails with 409. If the `.nupkg` push succeeds and the `.snupkg` push fails, a re-run fails too; the README documents pushing the symbols by hand.
- **`ci.yml`** jobs: `build-test-pack` (build, Release tests with allocation counts asserted, fuzz seed replay, pack, consumer smoke for G6); `debug-test` (every test in Debug with allocation counts reported but not asserted, `EW_RPC_ALLOCATION_ASSERTS=off`); `aot-smoke`; `tokeniser-differential` (the long tokeniser differential, scheduled and manual); `fuzz` (scheduled); `differential` (the §17.4 node job, a scheduled placeholder until P3). Pending: `geth-differential`, on the workflow's triggers (pull requests and pushes to `main` with the smaller input count; the weekly schedule and manual dispatch with the larger), failing on the §17.4 rule (every `Strict` accept that geth rejects; a `Compatible` or `Permissive` one unless flagged in `RawForwardingUnsafe(dialect)`, `Suspicious` or `JsonRpcMissing`, never by `OpaqueParams` alone), with pinned actions and a self-test that a known-bad pair fails. Pending: the long segmented equivalence categories run in the scheduled `tokeniser-differential` job, which fails unless each long suite reports a named passed test. Concurrency cancels only superseded pull-request runs.
- **`release.yml`:**
  - triggered by a `v*` tag or `workflow_dispatch`;
  - the publish job runs in the `production` environment, whose deployment rule allows only `v*` tags and which holds the `NUGET_USER` secret (the nuget.org username, an identifier). The environment has no required reviewers (single maintainer); a `release-tags` tag ruleset restricts who can create `v*` tags. The nuget.org Trusted Publishing policy pins the repository, `release.yml` and `production`, not the ref, so the deployment rule is what stops a branch run from obtaining a key. Setup is in `docs/maintenance.md`;
  - only the publish job has `id-token: write`; the gates job has no token and no secret;
  - refuses to run unless the licence gate (the `LICENSE` file is in the package) and the G6 gate pass (the known-violations form, §4.4);
  - repeats the CI gates, including the fuzz seed replay and the README gate, then packs and pushes.

No API key is stored anywhere; the only secret is `NUGET_USER` in the `production` environment.

### 16.5 Versioning

The policy:
- **Pre-release (ended with the first publish):** every version before the first NuGet publish was pre-release. Breaking API changes were allowed and were recorded only in `PublicAPI.Unshipped.txt`, with no migration note.
- **First publish:** at the first NuGet publish, `PublicAPI.Shipped.txt` is filled from `PublicAPI.Unshipped.txt` (done for 0.1.0, which leaves `PublicAPI.Unshipped.txt` holding only `#nullable enable`). The package-validation baseline cannot be set until a published version exists, so it is set when the first release after 0.1.0 is prepared (§16.3).
- **After it:** SemVer applies. Each later phase bumps the minor version until 1.0 (pre-1.0 minors may still break, as SemVer allows), and every break carries a migration note in the package README. P8 produces `1.0.0-rc.N`.
- **Tags** are `v{version}`. `0.0.1` was P0 and `0.1.0` is P1.
- **First publish is 0.1.0,** tag `v0.1.0`. The SemVer plan above applies after the first publish: later phases bump the minor version towards 1.0, pre-1.0 minors may break, and every break carries a migration note.

**Breaking changes after 0.1.0** (0.1.0 is published, so consumers can hold code written against it: each item marked Pending changes a member that 0.1.0 shipped and needs a migration note in the package README of the release that carries it):
- Already in 0.1.0, listed for history: `RpcParseResult.IsSuccess` became `IsPayloadSuccess`, with `AllMessagesSucceeded` added.
- Pending: `GetPayload` and `Slice` return `RpcByteSegments`; `PooledBufferWriter.WrittenSpan` is replaced by `WrittenSegments` and `SliceWritten`. Write segments in order (`foreach (ROS<byte> segment in envelope.GetPayload()) …`). An asynchronous writer flushes by sub-range: `Slice(new JsonRange(offset, 64 KiB))`, write its segments, `await FlushAsync`, repeat, because a ref struct cannot cross an `await`. Never copy a whole large payload into a `PipeWriter` with one `GetSpan` (§7.2).
- Pending: `RpcIngestOptions.TrustDeclaredLengthUpTo` is removed; a stream read holds at most 16 KiB before the first data byte, and `InitialBufferBytes` above 16,384 is clamped for the first rent.
- Pending: under the `Unknown` dialect, escaped methods and escaped validated values now make a message unsafe to forward raw (rule 3).
- Pending: a configuration with `MaxKeyBytes` above 2,046, `MaxIdBytes` above 2,048 or `MaxMethodBytes` above 341 fails validation.
- Pending: `RpcOutboundRequest.Body` takes an `RpcOutboundBody`, which owns the writer until the send completes.
- Pending: the `bool inMemberName` parameter of `RpcErrorMapping.GetCode` and `GetMessageUtf8` is renamed `inEnvelopeMember` (named arguments break; positional calls do not).

## 17. Testing

### 17.1 Conformance (MSTest 4)

- JSON-RPC 2.0 examples (§6.7).
- The profile and dialect matrices.
- Status precedence: multi-defect inputs report the lowest status value.
- Every invariant, with accept and reject cases.
- Every grammar row, including the geth edge cases (F12, F13, F20, F25).
- Deep-validation cases, including map duplicates by value and every `EvmLimits` bound.
- Ids, correlation (including the F19 shapes) and the registry check.
- Golden writer outputs, and writer-to-parser round trips. Until P5 brings `TryParseResponse`, the tests check writer output with `JsonDocument` instead.
- The tokeniser: a conformance corpus, and a token-level differential against `Utf8JsonReader` (§6.1).
- Dispositions and merging, including `Undecided`.
- EIP-712 vectors and recognisers.
- Raw transactions (all types and both wrappers), signing-hash vectors and signature bounds.
- Forwarding safety floor (P5): every `RawForwardingUnsafe` and `InspectionIncomplete` flag in both body modes, under each dialect; `OpaqueParams` accepted only for listed method ids; a raw-mode `"To"` message refused under `Unknown`; a `Compatible` response with two `id` or two `result` members fails.
- Subscription namespaces (P2): `eth_subscribe` → `eth`; `debug_eth_subscribe` → `debug`; `_subscribe` → `*_subscribe:*`; also `a_b_subscribe`, `eth__subscribe`, escaped kinds and object `params`.
- Correlation (P5): `"5"`, `5.0` and `5e0` against plan entry 5 give `Mismatch`; a 1,000-entry correlation without a plan stays within a linear bound.
- Duplicate-key cap: P3, a request with two nested maps of 1,024 keys of 1,024 bytes stays under 16 MiB, the same input under a 15 MiB cap fails with `ArenaExhausted`, and a forced-collision map fails closed at chain length 65; P5, objects of 65,536 four-character keys nested 8, 30 and 55 levels fail with `ArenaExhausted` at 32 MiB, and an object of 65,536 66-character keys parses.
- EVM budgets: P3, one transaction with 256 authorisations passes `TryGetSender` plus every authority, and the 513th recovery in a payload gives `LimitExceeded` while cached repeats are free; the slot totals; a 1,024-key map de-duplicated within a linear-time bound; `debug_traceTransaction` with `{}`, with no config, and with `disableStack` and `disableStorage` both true, each flagged `TraceOutputUnbounded`. P4, a typed-data document built to repeat a 128 KiB `encodeType` stops at the work budget, and a Permit2 batch of 1,024 details passes; `default(ABIDecodeLimits)` is rejected.
- Error mapping: every status to its code, message and HTTP status (§7.4), including `GetCode(RpcEnvelope, int)` equal to `TryWriteRejection` for every failed message; `PayloadTooLong` and the three `InvalidEscape` contexts once pending.
- **Pending, segmentation equivalence** (the segmentation tests):
  - level 1: the windowed tokeniser against the contiguous one and `Utf8JsonReader`, at every split, with payload chunks built by the production chunker, small geometries and production geometry, including the 191,993-byte clamp regression and sub-range readers;
  - level 2: every windowed helper (UTF-8 pieces, unescaper, Go fold, printable, number and whitespace scans) against its span form at every split;
  - level 3: whole-parser fingerprints (statuses, offsets, every `RpcMessage`, fields, flags, events, bytes behind every range) through span, sequence and stream ingest against borrowed, at small geometry with scaled caps (at least 30% `Success` messages per run) and at production geometry with boundary padding;
  - invariants S1 to S10 (§5.10.3), the caps at ±1 (§5.10.4), payload-chunk rent failure at the first, a middle and the last payload chunk for every entry point, and a supplied pool that returns arrays larger than asked;
  - the reciprocal chunk index at every boundary k·O ± 1 and at 2³⁰ − 1;
  - a stalled stream that declares 4 MiB holds at most 16 KiB before data (pool spy), and S10's chunk bound;
  - a secret written into `GetSpan` without `Advance` is zero after `Reset` and after `Dispose`, checked through `RecordingArrayPool`.

### 17.2 Allocation, layout and lifetime

- **Rows:** allocation assertions cover every §5.7 row, including the pipeline with no-op interceptors and events with an enabled no-op sink.
- **Measurement**: inside a GC-free window, the per-thread allocation counts of every thread that runs measured work are summed, and a process-wide cross-check with allowance 0 catches allocations on other threads. Every measured round is asserted; there is no minimum-of-N.
- **Warm-up** reaches the run's peak demand. The runtime's timer-queue locks are pre-warmed (F39), and that warm-up fails, rather than passes, if the runtime changes shape.
- **Concurrency:** rows run at concurrency 1, `ProcessorCount` and 1,000.
- **Gate:** 0 B/op while the §5.7 steady-state preconditions hold. The 1,000 row sets C ≥ 1,000. Rows at the default capacity assert **exactly** one state per excess envelope, and nothing else.
- **Debug builds:** a Debug job runs every test with allocation counts reported but not asserted (`EW_RPC_ALLOCATION_ASSERTS=off`). A guard test keeps `_MSTestEnableParentProcessQuery` off.
- **Pending:** multi-chunk span, sequence and stream parses, `RpcByteSegments` enumeration and `TryCopyTo`, `CopyTo` into a `PooledBufferWriter`, and segmented writer output, at 0 B within payload-chunk retention; a run beyond retention allocates only 64 KiB arrays (shown by a pool spy, not by large-object-heap size).
- `HttpClient` invoker test (P6): a stub handler counts body reads made before `SendAsync` returns. The count must be 0 (F29).
- Content-release test (P6): an HTTP/2 stub responds before the request body finishes, and the outbound body's bytes are not returned early; a resend and a middleware retry reuse them; the writer's mutating members throw while the body owns it.
- `Unsafe.SizeOf`: `RpcMessage` 72, `RpcField` 16, `RpcFact` 48, `RpcEnvelope` 16.
- Pipeline (P5): 0 B with 5 interceptors and a stage deadline armed.
- Content-release test extended to envelope ranges, if P6 adopts envelope-range bodies (§11.4).
- Use-after-dispose throws. Concurrent double-dispose is safe. A pool-recycling stress test confirms stale handles never read recycled state.

### 17.3 Pipeline, events and transports

- **Interceptors:**
  - order (requests forward, responses in reverse);
  - every response action on the client and proxy paths, including re-parse after mutation;
  - fault containment under both policies, and timeouts;
  - a non-cooperative interceptor, under `FailClosed`, fails its stage at 5 s, and the envelope is released only when its task completes;
  - under `Ignore`, the stage continues at 5 s without the interceptor's result, and the envelope is still released only when the task completes;
  - after expiry, a late `SetForward` (and each other mutation through the hook context) throws `ObjectDisposedException` and changes no disposition or response action, under both policies;
  - middleware retry and short-circuit.
- **Events:**
  - every catalogue id is emitted where documented;
  - redaction (no secrets in any event under any option);
  - rate limiting: one bucket per catalogue id, the shared consumer bucket (a flood of one consumer id suppresses another), `Error` levels unlimited, `SetRateLimit` at 0 and at its maximum with an exact refill (pending);
  - summaries: due 10 s after the first suppression, delivered with the next enabled event of any id, deferred by a quiet period, with an empty `RelatedId` for the consumer bucket;
  - the `Emit` result matrix: every `true` and `false` case of §13.3;
  - sink faults (9002 to every other sink, at most once a minute per registration) and `RpcChannelEventSink` drop behaviour;
  - pending (`contention-counters`): 16 threads flooding one id, the sum of the 9001 counts equals the suppressed events exactly, and a summary taken during the flood plus the next one conserve the total; the existing refill-interval tests unchanged.
- **Merger and egress** (P5): a 100-call batch at `MaxUpstreamBatch` = 1 against a stub returning 1 MiB per call keeps one upstream response live (pool spy); the cap tail gives -32003 with the right ids and event 4003 carries the count; a long client id near the cap does not trigger -32003; a destination stalled at 1 KiB/s is aborted after the grace and window, with every segment returned (`RecordingArrayPool.AssertEveryArrayReturnedOnce`) and `OutstandingBytes` back to its start; an oversize segment (size hint above 64 KiB) drains and returns once.
- **Budget scope** (P5): a scope refusal leaves pool and scope unchanged; a 4 MiB body cannot enter the small-body reserve and a 60-byte body can. P7: the per-tenant caps.
- **Filter map** (P5): cross-tenant poll and uninstall refused over HTTP; expiry after 5 minutes; a filter-method message without a budget scope refused with -32005 and `ForwardFailed` on a multi-tenant map and accepted on a single-tenant map.
- **HTTP:** a stub `HttpMessageHandler` covering caps, truncation, slow bodies, non-2xx, redirects, the failure-mapping table and timeouts; redirect detection for library-built, supplied-handler and supplied-client paths; a remote `http://` endpoint with an authenticator gives `InvalidState` before sending; `RpcEndpoint.ToString` and interpolation contain no secret (P6).
- **WebSocket:** `WebSocket.CreateFromStream` over in-memory duplex streams covering:
  - fragmentation and oversize messages;
  - binary frames and invalid UTF-8;
  - keep-alive;
  - backpressure in both directions;
  - subscriptions, including notifications before the subscribe response;
  - late responses;
  - reconnect and `SubscriptionLost`;
  - relay id mapping and cross-connection unsubscribe refusal;
  - (P7) `Preserve` over WebSocket refused without sending; a nested `"id":7` in an oversize result fails nothing; an oversize notification, with and without its id in the prefix, ends the right subscriptions; the early-notification hold overflows on bytes; a tombstone stops cross-delivery; a burst-then-stall message closes about 2 s after its last bytes; a notification-only batch over a relay cannot trip the unattributed-error reset; the subscription caps give -32005.

### 17.4 Differential job

- **Corpus** (`test/corpus/`):
  - escapes and fold variants (ASCII, `ſ`, `K`);
  - exact and folded duplicates;
  - `data` against `input`;
  - batch oddities and id forms;
  - block-id forms (bare hash, escaped tags);
  - leading zeros and `0X`;
  - long fully escaped keys and lone surrogates;
  - `params` before `method`;
  - storage-slot forms;
  - `to: null` / `"0x"` / absent;
  - `input: null` with `data`;
  - hex-case duplicates in maps;
  - blob sidecar count forms;
  - block-override key case variants;
  - F19 shapes;
  - typed data with duplicates, extra fields and imprecise numbers.
- **Execution:** the latest stable geth, Nethermind, reth, Erigon and Besu run as Docker dev nodes, with image tags pinned per run and recorded. The job runs on a schedule and before every release.
- **Observation:** an `eth_call` echo contract (returning `msg.data` and `address(this)`), plus error text.
- **Assertion:** for every payload accepted and forwarded under a profile, dialect and forwarding mode, every node in scope interprets the method and fields as the library does. This job resolves the [U] claims.
- **geth envelope differential** (pending): `test/geth-differential/` runs geth v1.17.10's own `parseMessage`, `fillMessage` and `isBatch` against the library on generated inputs in six configurations (three profiles × the `Geth` and `Unknown` dialects), and, with segmentation, on padded and large chunked inputs. The job MUST fail on: any disagreement on method, id or params for a message both accept; a message the library accepts under `Strict` that geth rejects; and a message the library accepts under `Compatible` or `Permissive` that geth rejects, unless the message carries a flag in `RawForwardingUnsafe(dialect)` or `Suspicious`, or `JsonRpcMissing` (a documented profile leniency, §6.5) (`OpaqueParams` alone never excuses it, because every 0.1.0 message carries it). A library rejection of what geth accepts is informational. Only geth v1.17.10's results (`new:` keys) count; the comparer's pre-1.17 emulation (`old:` keys) is informational. The comparer MUST fail on a short, empty or unreadable output file, and the job first checks that a known-bad pair fails.

### 17.5 Fuzzing

**Targets:**
- request and response parsers;
- the unescaper;
- grammars;
- deep validation;
- typed data;
- raw transactions and signing hashes;
- WebSocket assembly;
- the merger with random dispositions and actions.

**Properties:**
- no exception crosses the API;
- every range lies inside the unified space;
- results are deterministic;
- parse → canonicalise → parse is stable;
- nothing is read after dispose;
- merger output always parses as a valid response payload;
- pending: the chunked fingerprint equals the borrowed fingerprint at a geometry chosen from the input; existing seeds still parse byte for byte as before.

### 17.6 Benchmarks

| Suite | Cases |
| --- | --- |
| `RequestParse` | `eth_blockNumber`; `eth_call` (~400 B); `eth_sendRawTransaction` (1 KiB, 128 KiB, 4 MiB); batches of 10 and 100; all three profiles. From R-F: a fixed-cost row with the walk stubbed, and `ClearOnReturn` on and off |
| `MalformedInput` | Truncated, trailing, bad UTF-8, deep nesting |
| `MethodLookup` | Hits, misses, fold variants, prefix rules |
| `Facts` | First and cached `to`, selector, `value`; sender with a stub recovery |
| `TypedData` | String-form permit: parse, recognise, digest |
| `Response` | Parse plus correlate; 1k and 10k logs; a 500-transaction block |
| `Proxy` | Forward build (raw and canonical), merge, redact |
| `Pipeline` | 0, 1 and 5 no-op interceptors; middleware chain |
| `Events` | Disabled, enabled no-op sink, channel sink |
| `Transport` | HTTP loopback; WebSocket call and notification throughput |
| `Baselines` | `JsonDocument.Parse`; `JsonSerializer` into equivalent POCOs |
| `Pools` | State, small-buffer and large-buffer cycles, single-threaded and at 16 threads with a 1.5 µs gap (R-I baseline: `docs/benchmarks/baseline-pools/`). The barrier-per-invocation `Threads=16` rows keep their frozen sources; they are reported only and support no conclusion until R-F replaces them with fixed-duration rows |
| `Segmented` (pending; reported only) | `StreamAsync` with a cancellable caller token (`eth_blockNumber`, `eth_call`, `Batch100`); a "firewall profile" variant of `Span`, `Borrowed` and `StreamAsync` × `eth_blockNumber`, `eth_call`: Server GC, B = 1 GiB, an enabled discarding sink at `Information`, `ExchangeId = 0` (drawn from `NextExchangeId`) and a cancellable token |
| `Throughput` (R-F) | Aggregate parse-and-dispose throughput over fixed-duration runs at 1 to the physical core count, reporting operations per second and per-thread spread; tail latency at 70% of peak, closed loop, at least 60 s; retained bytes after a defined burst and after 60 s idle, with RSS |
| `Segmented` (pending) | `RequestParse` at 65,535, 65,536 and 65,537 B; 4 MiB chunked against borrowed; batches of 100 at about 1 MiB and 4 MiB; stream ingest at 64 KiB, 4 MiB, 25,000,000 B and 32 MiB with and without a declared length (raised limits), each with peak `OutstandingBytes`; span and sequence copies at 4 MiB; contiguous against windowed tokenising, a string straddling every boundary; 8 and 64 parallel 4 MiB stream parses; a 25 MB `PooledBufferWriter` output |

**Method**. Benchmark timings follow §18: the reference host, pinned launches, interleaved launches and an A/A pair, the H₉₉ rule and the pass rule R̂ ≤ T and U₉₉ ≤ T + 0.01. "0 B" for a gated row is decided by the deterministic allocation tests (§17.2) for every path the row exercises. BenchmarkDotNet's allocated bytes are reported; a non-zero BenchmarkDotNet figure where the deterministic test shows 0 B is investigated with the deterministic allocation harness and recorded, and is not a gate failure by itself. `segmented-baseline` investigates the 1 B/op of `StreamAsync RawTx4MiB` that way and records the cause.

### 17.7 Pools and lifetime

Each item below is an automated test; most exist today.
- **Pool exactness under contention:** no spurious miss and no spurious drop at any stripe count; the double collect; a corrupt slot counted and treated as a miss or drop.
- **Small-pool retention:** each class keeps max(C, min(4C, 4 MiB / length)) arrays and no more; with a budget, retained bytes never exceed it.
- **Large-pool retention:** `LargeBufferRetention` per class up to `MaxRetainedBufferBytes`; classes above it dropped.
- **Table retention:** 128 KiB per table and the 32 MiB budget; the rest goes back to the shared pool.
- **Lease:** a duplicate release is ignored and counted, and the state is pooled once.
- **Resurrection:** a consumer finaliser that disposes an envelope never lets the state's queued finaliser touch the next tenant; the runtime-assumption test of F40 runs as a gate on every runtime major.
- **Finaliser:** a leaked envelope returns its buffers and budget; a finalised state is never pooled.
- **Supplied pool that throws:** on rent (the reservation is released, the exception propagates) and on return (every buffer attempted, the budget settled once, the first exception rethrown, the state not pooled), on the dispose, recycle, writer and duplicate-key paths (§5.5.6).
- **Quarantine:** a stream that ignores cancellation, abandoned at the deadline, with the late completion and with the finaliser; a stale timer on a reused state touches nothing.
- **Cancellation:** caller cancellation against the deadline (the first under the gate decides); pending (§5.6): prompt abandonment for a stream that ignores its token, and a continuation that never runs inside `Cancel()` with a dispatch that allocates nothing.
- **Budget:** every refusal row of §5.5.3 leaves `OutstandingBytes` at its starting value.
- **`GetPayload`:** exact bytes, with a byte-order mark under `Compatible`, on every entry point; `InvalidOperationException` for a failing memory manager.
- **Pending:**
  - padded slots: the existing exactness tests (double collect, no spurious miss or drop at every stripe count, corrupt-slot counting) stay green; slot i maps to element i × stride for capacities 1, 64 and 16,384 (padded) and 16,385 (dense), with `Count` correct in both layouts;
  - `OutstandingBytes` stays exact: every existing budget test is unchanged (a refusal leaves it unchanged; one settlement per rent and return; a supplied small pool that returns a short array and then throws from `Return`);
  - exchange ids: 16 threads × 10,000 draws are all unique, each thread's sequence increases, and the maximum is the start plus the total;
  - allocation: the `AllocationGuarantee` rows at concurrency 1, `ProcessorCount` and 1,000 stay at 0 B per operation; the Native AOT smoke stays green, including `Thread.GetCurrentProcessorId`.

## 18. Performance targets

These are provisional and become CI gates after calibration on bare metal (a gate fails on +10% time or any new allocation). The probe figures in §3.1 are indicative only.

**Reference host.** Timings count only from the reference host:
- homogeneous cores, or launches pinned to one core type;
- turbo and frequency state recorded; no other tenants; 1-minute load below 1.5 at every launch;
- CPU model and microcode recorded per launch;
- every launch pinned to the same core set (BenchmarkDotNet `--affinity` and `taskset` on the `dotnet run`), with interleaved launches and an A/A pair.

Until a bare-metal host exists, the R-I virtual machine, with pinned launches, is the reference host for the segmented-payload gates (G0, G0b, CC1, CC2, G1 to G8) only. R-F decisions, contended (multi-thread) conclusions, any restatement of the contended figures of the R-I pool baseline, and every target below that becomes a CI gate need bare metal.

**Gate statistic.** R̂ is the ratio of the change's geometric mean to the base's over interleaved launches, with ln(Mean) per launch. The Welch interval on the difference of the mean ln(Mean) values gives the lower and upper 99% bounds L₉₉ and U₉₉. A row passes when R̂ ≤ T and U₉₉ ≤ T + 0.01. H₉₉ = t₀.₉₉₅(2N − 2) × σ × √(2/N) is the pooled 99% half-width on R̂ after N launches per side, where σ = √((var(ln a) + var(ln b)) / 2), and var(ln a) and var(ln b) are the sample variances of ln(Mean) over the base's and the change's launches. A result counts only if the row resolves it: if H₉₉ after 10 launches per side exceeds 0.01, the row is **underpowered**, is reported with its H₉₉, and is decided case by case. At N = 10, t = 2.878 and H₉₉ = 1.287σ, so a row qualifies only when its pinned σ is at most 0.78%; at σ = 1% a row needs 16 launches per side, and at σ = 1.5% 32. H₉₉ is a half-width, not a minimum detectable effect: a detectable effect also needs a power term. Under this rule a true +3% regression passes with probability 0.6% to 0.7% at σ = 1% to 2%.

**Contended rows** use fixed-duration runs that report aggregate operations per second and per-thread spread. The existing barrier-per-invocation `Threads=16` rows stay as they are (their sources are frozen); they are reported only, and support no conclusion until R-F replaces them.

**0 B** for a gated row comes from the deterministic allocation tests (§17.2, §17.6 method), not from BenchmarkDotNet's figure.

**Status at `2d9fb2a`**: an earlier `eth_call` ratio target was unmet (3.09× at P1, 3.17× after R-I, against 2.5×), as was the `eth_blockNumber` ratio (4.45× at P1). The ratio target and its 1.6 µs ceiling contradicted each other (the measured bare walk is 0.23 µs, so 2.5× is 0.58 µs), so the absolute rows below replace them. The contended-throughput cost of the exact pools (R18, §19) stays open until R-F, restated against these rows.

| Scenario | Target |
| --- | --- |
| Fixed cost: parse + dispose `eth_blockNumber`, borrowed, Strict | ≤ 200 ns (VM today: 384 ns); 0 allocations |
| Fixed cost: stream with a buffered body, over span | ≤ 100 ns more than span (VM today: 246 ns) |
| Per-byte cost above the fixed cost: one long string (4 MiB raw transaction, borrowed) | ≤ 0.05 ns/B (VM today: about 0.037) |
| Per-byte cost: dense JSON (`Batch100`, borrowed) | ≤ 2.0 ns/B (VM today: about 2.4) |
| P3 extraction budget: `eth_call` call object, extraction and deep validation | ≤ 300 ns above the P1 parse of the same payload |
| `eth_call` (~400 B), Strict, against a bare `Utf8.IsValid` + `Utf8JsonReader` walk (`ReaderWalk`) of the same payload | Drift control only: the ratio is reported, never gated |
| Aggregate throughput, parse + dispose, firewall profile | ≥ 0.8 × threads × the single-thread rate, up to the physical core count |
| Tail latency at 70% of peak, closed loop, ≥ 60 s | p99 ≤ 4 × p50; p99.9 ≤ 10 × p50 |
| Memory after a defined burst and after 60 s idle | Retained bytes ≤ the §5.8 figure for the host; RSS reported |
| Suppressed event, 16 threads, one id | ≤ 50 ns per event |
| P5: dense response parse (`eth_getLogs`, 1k and 10k logs) | ≤ 3 ns/B |
| Native AOT, `RequestParse` rows | Reported |
| Cached `TryGetTo` + `TryGetFunctionSelector` | ≤ 30 ns |
| Batch of 100 `eth_getBalance` | ≤ 60 µs, 0 allocations |
| ≈ 4 MiB `eth_sendRawTransaction` payload (inside the 4 MiB limit), end to end with the fused grammar and hex decode | ≤ 3 ms (about 0.45 ms walk + 0.9 ms decode + 0.15 ms clear measured) |
| Method lookup | ≤ 15 ns |
| Malformed JSON rejection | ≤ 12 µs and 0 B (the R1 spike measured 0.08-0.45 µs for the non-throwing tokeniser) |
| Typed-data permit, parse to digest | ≤ 15 µs |
| Pipeline overhead with 5 no-op synchronous interceptors | ≤ 100 ns per envelope |
| Event with disabled sinks | ≤ 2 ns |
| Event delivered to a no-op sink | ≤ 50 ns |
| WebSocket notification relay (parse, intercept, map, write) | ≤ 2 µs per 1 KB |
| Pending: every single-chunk parse row | Within +2% of the `segmented-baseline` run (T = 1.02 by the gate statistic above over interleaved launches, never a single run); 0 B |
| Pending: `PoolBenchmarks` `StateCycle`, `SmallBufferCycle`, `LargeBufferCycle` and `ParseEthCall` at `Threads=1`; `PoolPathParseBenchmarks` without `ReaderWalk` (12 rows); `RequestParseBenchmarks` `Strict` × `Span`, `Borrowed`, `StreamAsync` × the single-chunk payloads `EthBlockNumber`, `EthCall`, `RawTx1KiB`, `Batch10` and `Batch100` (15 rows); the single-thread `EventsBenchmarks` rows | T = 1.02 against the `spec-alignment-fixes` commit (CC1) and against `2d9fb2a` (CC2); 0 B. The `Threads=16` rows are reported only |
| Pending: cumulative gate G8, the segmentation tip against `2d9fb2a`, over `RequestParseBenchmarks` (the 5 single-chunk payloads above × 3 profiles × `Span`, `Borrowed`, `StreamAsync`: 45 rows), the `PoolPathParseBenchmarks` single-chunk rows (`EthBlockNumber`, `EthCall`, `Batch100` × 3: 9 rows) and `PoolBenchmarks` `ParseEthCall` at `Threads=1` (2 rows). `MalformedInputBenchmarks` is excluded because `segmented-baseline` changes its source | T = 1.02; 0 B. On a miss, the missed rows are run at each landed package commit in one quiet window, and the responsible package fixes them or the maintainers decide |
| Pending: span parse at 4 MiB, and 128 KiB on every entry point | ≤ 1.05 × baseline; 0 B; peak `OutstandingBytes` ≤ 1.05 × L |
| Pending: stream ingest at 4 MiB, 25 MB and 32 MiB, no declared length | Better than baseline on time (target ≤ 0.9 ×) and memory: peak `OutstandingBytes` ≤ 1.04 × L + 64 KiB; 0 B within retention |
| Pending: windowed against contiguous tokenise and walk | ≤ 1.10 ×; ≤ 1.15 × for a long string straddling every boundary |
| Pending: 25 MB `PooledBufferWriter` output | No array above 64 KiB; 0 B within retention |

## 19. Risk register

| # | Risk | Mitigation |
| --- | --- | --- |
| R1 | `Utf8JsonReader`'s exception path is too costly under attack (about 9 µs and 0.9 KB per malformed payload) | **Closed (2026-11-25):** a non-throwing tokeniser is used everywhere. §10.5 streaming stays open for P5. |
| R2 | Non-geth node behaviour is unverified; geth's own behaviour changes with its toolchain | Differential job; `Unknown` dialect; canonical forwarding. Trigger: if geth moves to `encoding/json/v2`, re-verify F9, whose v2 fold also removes `_` and `-` |
| R3 | `DataTypes` gaps (blob wrapper, signing hash, signature bounds) | Implemented here (§9.9, §9.10); proposed upstream |
| R4 | EIP-7594 wrapper details and the Permit2 address are unconfirmed | Confirm in P3 and P4 before use |
| R5 | `DataTypes` 2.1.0 pulls EF Core into every consumer of the package | The interim exclusion lets the repository build and test. The strict gate was waived for 0.1.0 (§4.4): the release gate tolerates only the 10 known packages, and the package README warns consumers. The waiver ends when `DataTypes` ships without EF Core |
| R6 | Lifetimes of pooled spans, refs and memory cannot be enforced by the compiler | By-value indexer; documentation; Debug poisoning; fuzz assertion. Accepted residual hazards: (1) the stream read's recycle action matches on a 16-bit value-task version, so a `GetResult` suspended across 65,536 later operations on the same state could act on the wrong one; (2) a pool head's 43-bit tag means ABA needs 2⁴³ successful swaps on one head while one thread is suspended. |
| R7 | Node output varies across chains and L2s | Response profiles; lenient view grammars; unknown fields flagged |
| R8 | GPL-3.0 obligations for third-party products that link the library (accepted) | Contributor agreements before external contributions keep the owner's freedom |
| R9 | `DataTypes` trim or AOT warnings | Partly de-risked: a trimmed self-contained publish against `DataTypes` 2.1.0 (EF Core excluded) produced no warnings [V: geth source]. A Native AOT smoke runs from P0. `DataTypes` 2.1.0 declares `IsAotCompatible=False` and `IsTrimmable=False` [V: DataTypes csproj], so its AOT and trim analysers are off; the smoke app is the evidence. |
| R10 | `DataTypes` major-version changes | Version range below the next major; CI on minors |
| R11 | Interceptors and sinks run untrusted-quality consumer code on hot paths | Fault containment, time budgets, rate limiting, documented performance expectations |
| R12 | `EventSource` is disabled under Native AOT by default [V: P0 AOT smoke] | Sinks, metrics and activities do not depend on it; documented. Consumers who need it set `EventSourceSupport`. |
| R13 | Pooled request bodies released while HTTP/2 is still writing them | The outbound body owns its bytes until every serialisation has finished and the response is disposed (§14.1); test in §17.2 |
| R14 | Node-global state (filters, and subscriptions on shared sockets) crossing tenants | `RpcFilterMap`, `RpcSubscriptionMap`, §15.3 rule 13 |
| R15 | Retention pinned at an attacker-raised peak for the pool's lifetime | The §5.8 bound; `MaxOutstandingBytes` SHOULD be set; host concurrency limits; one pool per process or listener |
| R16 | Reliance on runtime internals: weak-reference clearing order and `SuppressFinalize` of queued finalisers (F40); tests reflecting into the runtime's timer queue (F39) | Runtime-assumption tests on CoreCLR and Native AOT, re-run on each runtime major; the lease makes a failed assumption harmless; the warm-up fails rather than passes if the runtime changes |
| R17 | Pending: a payload-chunk boundary differential (the parse depends on where boundaries fall) | One clamped index function; guards from the library's own copy (S1); four test levels, fuzzing and the geth differential with chunked inputs (§17.1, §17.4) |
| R18 | Exactness costs contended throughput (R-I) | Measured and recorded; `contention-counters` for the behaviour-preserving parts; the rest in R-F on bare metal |
| R19 | Per-tenant starvation of shared limits (B, event buckets, an upstream socket's pending calls and subscriptions, filter ids) | `RpcBudgetScope`, the small-body reserve and per-tenant caps; host per-tenant concurrency limits (§5.11) |
| R20 | The benchmark host cannot resolve the gates (a virtual machine on a hybrid-core CPU) | Pinned launches, the H₉₉ rule and underpowered rows decided case by case; bare metal before R-F |

## 20. Decision log

Removed from this document. The decision history is not published.

## 21. Implementation phases

| Phase | Version | Deliverable | Exit criteria |
| --- | --- | --- | --- |
| P0 | 0.0.1 | Scaffolding (§16): props, central package management, analyzers, PublicAPI, pack and publish scripts, CI and release workflows, solution hygiene, AOT and consumer smoke apps, interim EF Core exclusion, benchmark baselines | A valid `.nupkg` and `.snupkg`; CI green, verified on GitHub through a draft PR (planned; until then each CI step has run locally); nothing published |
| P1 | 0.1.0 | Buffers, arena, handles (seqlock, finaliser), pools and budget, ingest, unescaper, key matcher and folding, envelope walk (no `Skip`), limits, invariants, profiles and dialects (envelope-level rows), status precedence, batch rules, error mapping, error and batch writers, event hub and parse events, Solana placeholders. **R1 decision** (taken early in P1), and the non-throwing tokeniser. | §17.1 envelope-level rows and the §17.2 rows P1 can meet (the HTTP rows are P6) green; fuzz harness running; R1 decided |
| Remediation and segmentation | after 0.1.0 (version chosen at release preparation) | P1 remediation R-A to R-E, R-H and R-I (done); then, in order, `ingest-cancellation-dispatch` (§5.6), `spec-alignment-fixes` (the other Pending corrections, with the README, flag-set, dialect and range-check changes), `contention-counters` (inserted before `segmented-baseline`, so the segmentation baseline `BASE_SEG`, the `segmented-baseline` commit, includes it) and `segmented-payloads` (§5.10), whose first package is `segmented-baseline`; then R-F (performance, §18) | Each package's own acceptance criteria; its §17 rows green; `contention-counters` meets its CC1 and CC2 gates (§18) or the miss is explicitly accepted. Each package, when it lands, removes its own Pending markers (§0); the final package verifies that none of its markers remains |
| P2 | 0.2.0 | Registry, suffix and prefix rules, Appendix A, classification, fold-variant detection, `RpcMethodDescriptor` and `GetDescriptor`; the subscription namespace rule; `TenantBoundId` on the filter methods | Lookup within target; table review |
| P3 | 0.3.0 | EVM extraction, deep validation, grammar, facts, enumerators, ABI bridge, raw transactions, blob wrapper, signing hash, bounds, recovery interface and recovery budget, slot totals, the request duplicate-key cap and hashed map checks, trace flags, URI redaction; **differential harness** (Docker runner, echo contract) | Differential corpus (request items) green on latest geth |
| P4 | 0.4.0 | EIP-712 parse, validation, views, digest with the work-unit budgets, recognisers; sign payloads | Vectors green; typed-data target met |
| P5 | 0.5.0 | Responses: parse, correlate, error and result views; request writer; dispositions; forward builder with the safety floor and exchange limits; incremental merger and drain mode; exact plan-id and hashed correlation; canonicaliser; redactor; `RpcBudgetScope` and the small-body reserve; `RpcFilterMap`; **pipeline (interceptors) for the merger path**, with the per-exchange deadline | Correlation and merge matrices green |
| P6 | 0.6.0 | HTTP transport, **middleware**, transport events, metrics and activities, `RpcChannelEventSink` and `RpcEventRecord`; handler hardening, credential and `RpcEndpoint` rules; envelope-range bodies (MAY); a channel sink without one lock per write | §17.3 HTTP green; the §17.2 HTTP invoker and content-release rows green |
| P7 | 0.7.0 | WebSocket connection, client, server connection, subscriptions, relay map, notification interceptors, WebSocket events, the §14.5 limits and per-tenant caps | §17.3 WebSocket green |
| P8 | 1.0.0-rc | Full differential matrix, fuzzing campaign, gates frozen, `EventSource`, README, agent-context doc, `/samples/` (§16.1) | All gates green; no [U] claim that code depends on |

Each phase depends only on earlier phases:
- P1 tests use an empty registry; method-level profile rows are tested in P2 and P3.
- The response profile and response-side corpus items land in P5.
- Telemetry (metrics and activities) and the HTTP parts of redaction land in P6.
- `RpcFilterMap` lands in P5; `RpcSubscriptionRegistry` lands in P7. P5's `ForConnection` expectation is completed in P7.
- Each phase's differential exit covers only that phase's features.

## Appendix A: EVM method table

Params use only `RpcParamKind` names (Appendix F). A `?` marks an optional (trailing) parameter. Results use only `RpcResultSchema` names.

| Flag abbreviation | Flag |
| --- | --- |
| `Mut` | Mutating |
| `Tx` | SubmitsTransaction |
| `Key` | UsesNodeKeys |
| `Sig` | Signing |
| `Sec` | MayContainSecrets |
| `Priv` | Privileged |
| `Pvy` | PrivacySensitive |
| `FS` | FileSystemAccess |
| `St` | Stateful |
| `WS` | RequiresWebSocket |
| `Idem` | Idempotent |
| `Sim` | Simulation |
| `Dep` | Deprecated |
| `NS` | NonStandard |
| `Wal` | WalletOnly |

**Cost:** L, M, H, U (Unbounded). **Risk:** Lo, Me, Hi, Cr.

**Sources:**
- Signatures are verified against geth v1.17.10 for every method present there.
- `NS` means "not in the execution-apis standard", not "unverified"; many `NS` rows exist in geth.
- Rows for methods **absent** from geth v1.17.10 are [U]: `Dep` rows, `Wal` rows, `trace_*`, `eth_callMany`, `eth_sendRawTransactionConditional`, `eth_getAccount`.
- Where geth makes a block parameter optional, the table shows `BlockId?`.

| Method | Intent | Cost | Risk | Flags | Params | Result |
| --- | --- | --- | --- | --- | --- | --- |
| `web3_clientVersion` | Metadata | L | Lo | Idem, Pvy | `[]` | String |
| `web3_sha3` | Metadata | L | Lo | Idem | `[Data]` | Hash |
| `net_version` | NetworkInfo | L | Lo | Idem | `[]` | String |
| `net_listening` | NetworkInfo | L | Lo | Idem | `[]` | Bool |
| `net_peerCount` | NetworkInfo | L | Lo | Idem, Pvy | `[]` | Quantity |
| `rpc_modules` | Metadata | L | Lo | Idem, Pvy | `[]` | Opaque |
| `eth_chainId` | Metadata | L | Lo | Idem | `[]` | Quantity |
| `eth_config` | Metadata | L | Lo | Idem | `[]` | Opaque |
| `eth_syncing` | NetworkInfo | L | Lo | Idem | `[]` | SyncStatus |
| `eth_blockNumber` | QueryBlocks | L | Lo | Idem | `[]` | Quantity |
| `eth_gasPrice` | FeeEstimate | L | Lo | Idem | `[]` | Quantity |
| `eth_maxPriorityFeePerGas` | FeeEstimate | L | Lo | Idem | `[]` | Quantity |
| `eth_blobBaseFee` | FeeEstimate | L | Lo | Idem | `[]` | Quantity |
| `eth_baseFee` | FeeEstimate | L | Lo | Idem, NS | `[]` | Quantity |
| `eth_feeHistory` | FeeEstimate | M | Lo | Idem | `[QuantityOrDecimal, BlockTag, FloatArray]` (geth requires all three; it silently caps `blockCount` at 1,024) | FeeHistory |
| `eth_accounts` | AccountManagement | L | Me | Idem, Pvy, Key | `[]` | AddressArray |
| `eth_getBalance` | ReadState | L | Lo | Idem | `[Address, BlockId?]` | Quantity |
| `eth_getCode` | ReadState | L | Lo | Idem | `[Address, BlockId?]` | Data |
| `eth_getStorageAt` | ReadState | L | Lo | Idem | `[Address, StorageSlot, BlockId?]` | Data |
| `eth_getStorageValues` | ReadState | M | Lo | Idem, NS | `[StorageValuesRequest, BlockId?]` | Opaque |
| `eth_getTransactionCount` | ReadState | L | Lo | Idem | `[Address, BlockId?]` | Quantity |
| `eth_getProof` | ReadState | M | Lo | Idem | `[Address, StorageSlotArray, BlockId?]` | AccountProof |
| `eth_getAccount` | ReadState | L | Lo | Idem, NS | `[Address, BlockId?]` (not in geth; other clients [U]) | Opaque |
| `eth_getBlockByHash` | QueryBlocks | M | Lo | Idem | `[Hash32, Bool]` | Block |
| `eth_getBlockByNumber` | QueryBlocks | M | Lo | Idem | `[BlockTag, Bool]` | Block |
| `eth_getHeaderByHash` | QueryBlocks | L | Lo | Idem, NS | `[Hash32]` | Header |
| `eth_getHeaderByNumber` | QueryBlocks | L | Lo | Idem, NS | `[BlockTag]` | Header |
| `eth_getBlockReceipts` | QueryReceipts | M | Lo | Idem | `[BlockId]` | ReceiptArray |
| `eth_getBlockTransactionCountByHash` | QueryBlocks | L | Lo | Idem | `[Hash32]` | Quantity |
| `eth_getBlockTransactionCountByNumber` | QueryBlocks | L | Lo | Idem | `[BlockTag]` | Quantity |
| `eth_getUncleCountByBlockHash` | QueryBlocks | L | Lo | Idem | `[Hash32]` | Quantity |
| `eth_getUncleCountByBlockNumber` | QueryBlocks | L | Lo | Idem | `[BlockTag]` | Quantity |
| `eth_getUncleByBlockHashAndIndex` | QueryBlocks | L | Lo | Idem | `[Hash32, Quantity64]` | Block |
| `eth_getUncleByBlockNumberAndIndex` | QueryBlocks | L | Lo | Idem | `[BlockTag, Quantity64]` | Block |
| `eth_getTransactionByHash` | QueryTransactions | L | Lo | Idem | `[Hash32]` | Transaction |
| `eth_getTransactionByBlockHashAndIndex` | QueryTransactions | L | Lo | Idem | `[Hash32, Quantity64]` | Transaction |
| `eth_getTransactionByBlockNumberAndIndex` | QueryTransactions | L | Lo | Idem | `[BlockTag, Quantity64]` | Transaction |
| `eth_getRawTransactionByHash` | QueryTransactions | L | Lo | Idem | `[Hash32]` | Data |
| `eth_getRawTransactionByBlockHashAndIndex` | QueryTransactions | L | Lo | Idem | `[Hash32, Quantity64]` | Data |
| `eth_getRawTransactionByBlockNumberAndIndex` | QueryTransactions | L | Lo | Idem | `[BlockTag, Quantity64]` | Data |
| `eth_getTransactionReceipt` | QueryReceipts | L | Lo | Idem | `[Hash32]` | Receipt |
| `eth_getLogs` | QueryLogs | U | Me | Idem | `[FilterObject]` | LogArray |
| `eth_newFilter` | ManageFilters | M | Me | St | `[FilterObject]` | FilterId |
| `eth_newBlockFilter` | ManageFilters | L | Me | St | `[]` | FilterId |
| `eth_newPendingTransactionFilter` | ManageFilters | M | Me | St, Pvy | `[Bool?]` | FilterId |
| `eth_getFilterChanges` | ManageFilters | M | Lo | St | `[FilterId]` | HashOrLogArray |
| `eth_getFilterLogs` | ManageFilters | U | Me | St | `[FilterId]` | LogArray |
| `eth_uninstallFilter` | ManageFilters | L | Lo | St | `[FilterId]` | Bool |
| `eth_subscribe` | Subscribe | M | Me | St, WS | `[SubscriptionKind, SubscriptionOptions?]`, classified by kind (below, F32) | SubscriptionId |
| `eth_unsubscribe` | Unsubscribe | L | Lo | WS | `[SubscriptionId]` (every `*_unsubscribe` is equivalent in geth, §8.2) | Bool |
| `eth_subscription` | ServerPush | L | Lo | WS | `[SubscriptionNotification]` (server to client; `params` is an object) | (none) |
| `eth_call` | Simulate | H | Lo | Idem, Sim | `[CallObject, BlockId?, StateOverride?, BlockOverrides?]` | Data |
| `eth_estimateGas` | Simulate | H | Lo | Idem, Sim | `[CallObject, BlockId?, StateOverride?, BlockOverrides?]` | Quantity |
| `eth_createAccessList` | Simulate | H | Lo | Idem, Sim | `[CallObject, BlockId?, StateOverride?]` | AccessListResult |
| `eth_simulateV1` | Simulate | U | Me | Idem, Sim | `[SimulatePayload, BlockId?]` | SimulateResult |
| `eth_callMany` | Simulate | U | Me | Idem, Sim, NS | `[Opaque, Opaque?, Opaque?]` | Opaque |
| `eth_fillTransaction` | Simulate | M | Lo | Idem, NS | `[CallObject]` | Opaque |
| `eth_sendRawTransaction` | SubmitTransaction | L | Hi | Mut, Tx | `[RawTransaction]` | Hash |
| `eth_sendRawTransactionSync` | SubmitTransaction | M | Hi | Mut, Tx, NS | `[RawTransaction, JsonUInt?]` | Receipt |
| `eth_sendRawTransactionConditional` | SubmitTransaction | L | Hi | Mut, Tx, NS | `[RawTransaction, Opaque]` | Hash |
| `eth_sendTransaction` | SubmitTransaction | L | Cr | Mut, Tx, Key, Sig | `[CallObject]` | Hash |
| `eth_resend` | SubmitTransaction | L | Cr | Mut, Tx, Key, Sig, NS | `[CallObject, Quantity256?, Quantity64?]` | Hash |
| `eth_signTransaction` | Sign | L | Cr | Key, Sig | `[CallObject]` | Opaque |
| `eth_sign` | Sign | L | Cr | Key, Sig | `[Address, Data]` | Data |
| `eth_signTypedData` | Sign | L | Cr | Sig, Wal | `[Opaque, Opaque]` (legacy; order varies by wallet) | Data |
| `eth_signTypedData_v3` | Sign | L | Cr | Sig, Wal | `[Address, TypedData]` | Data |
| `eth_signTypedData_v4` | Sign | L | Cr | Sig, Wal | `[Address, TypedData]` | Data |
| `wallet_sendCalls` | SubmitTransaction | L | Cr | Mut, Tx, Sig, Wal | `[Opaque]` (EIP-5792) | Opaque |
| `wallet_grantPermissions` | Wallet | L | Cr | Mut, Sig, Wal | `[Opaque]` (session keys) | Opaque |
| `wallet_switchEthereumChain` | Wallet | L | Cr | Mut, Wal | `[Opaque]` | Null |
| `wallet_addEthereumChain` | Wallet | L | Cr | Mut, Wal | `[Opaque]` | Null |
| `wallet_invokeSnap`, `wallet_snap` | Wallet | L | Cr | Mut, Wal | `[Opaque]` | Opaque |
| `eth_pendingTransactions` | Mempool | M | Me | Pvy, Key | `[]` | TransactionArray |
| `personal_sign` | Sign | L | Cr | Key, Sig, Sec, Dep | `[Data, Address, Secret?]` | Data |
| `personal_ecRecover` | Metadata | L | Lo | Idem, Dep | `[Data, Data]` | Address |
| `personal_unlockAccount` | AccountManagement | L | Cr | Key, Sec, Priv, Dep | `[Address, Secret, JsonUInt?]` | Bool |
| `personal_sendTransaction` | SubmitTransaction | L | Cr | Mut, Tx, Key, Sig, Sec, Dep | `[CallObject, Secret]` | Hash |
| `personal_signTransaction` | Sign | L | Cr | Key, Sig, Sec, Dep | `[CallObject, Secret]` | Opaque |
| `personal_newAccount` | AccountManagement | L | Cr | Mut, Key, Sec, Priv, Dep | `[Secret]` | Address |
| `personal_importRawKey` | AccountManagement | L | Cr | Mut, Key, Sec, Priv, Dep | `[Secret, Secret]` (the first is a private key) | Address |
| `personal_listAccounts` | AccountManagement | L | Me | Pvy, Key, Dep | `[]` | AddressArray |
| `personal_lockAccount` | AccountManagement | L | Hi | Mut, Key, Priv, Dep | `[Address]` | Bool |
| `eth_coinbase` | Metadata | L | Lo | Pvy, Dep | `[]` | Address |
| `eth_mining` | Mining | L | Lo | Dep | `[]` | Bool |
| `eth_hashrate` | Mining | L | Lo | Dep | `[]` | Quantity |
| `eth_getWork` | Mining | L | Hi | Priv, Dep | `[]` | DataArray |
| `eth_submitWork` | Mining | L | Cr | Mut, Priv, Dep | `[Data, Hash32, Hash32]` | Bool |
| `eth_submitHashrate` | Mining | L | Hi | Mut, Dep | `[Hash32, Hash32]` | Bool |
| `eth_protocolVersion` | Metadata | L | Lo | Dep | `[]` | String |
| `txpool_status` | Mempool | L | Lo | Idem | `[]` | Opaque |
| `txpool_content` | Mempool | H | Me | Idem, Pvy | `[]` | Opaque |
| `txpool_contentFrom` | Mempool | M | Me | Idem, Pvy | `[Address]` | Opaque |
| `txpool_inspect` | Mempool | H | Me | Idem, Pvy | `[]` | Opaque |
| `debug_traceTransaction` | Trace | H | Me | Idem, Priv | `[Hash32, TraceConfig?]` | Trace |
| `debug_traceCall` | Trace | H | Me | Idem, Sim, Priv | `[CallObject, BlockId?, TraceCallConfig?]` | Trace |
| `debug_traceBlockByNumber` | Trace | U | Hi | Idem, Priv | `[BlockTag, TraceConfig?]` | Trace |
| `debug_traceBlockByHash` | Trace | U | Hi | Idem, Priv | `[Hash32, TraceConfig?]` | Trace |
| `debug_traceBlock` | Trace | U | Hi | Idem, Priv | `[Data, TraceConfig?]` | Trace |
| `debug_traceBadBlock` | Trace | U | Hi | Idem, Priv | `[Hash32, TraceConfig?]` | Trace |
| `debug_traceBlockFromFile` | Trace | U | Cr | Priv, FS | `[String, TraceConfig?]` | Trace |
| `debug_standardTraceBlockToFile` | Trace | U | Cr | Priv, FS | `[Hash32, Opaque?]` | StringArray |
| `debug_standardTraceBadBlockToFile` | Trace | U | Cr | Priv, FS | `[Hash32, Opaque?]` | StringArray |
| `debug_intermediateRoots` | Trace | H | Hi | Idem, Priv | `[Hash32, TraceConfig?]` | HashArray |
| `debug_getRawHeader` | QueryBlocks | L | Lo | Idem, Priv | `[BlockId]` | Data |
| `debug_getRawBlock` | QueryBlocks | M | Lo | Idem, Priv | `[BlockId]` | Data |
| `debug_getRawReceipts` | QueryReceipts | M | Lo | Idem, Priv | `[BlockId]` | DataArray |
| `debug_getRawTransaction` | QueryTransactions | L | Lo | Idem, Priv | `[Hash32]` | Data |
| `debug_getBadBlocks` | Trace | M | Hi | Priv, FS | `[String?]` | Opaque |
| `debug_storageRangeAt` | ReadState | H | Me | Idem, Priv | `[BlockId, JsonInt, Address, Data, JsonInt]` | Opaque |
| `debug_accountRange` | ReadState | U | Hi | Idem, Priv | `[BlockId, Data, JsonInt, Bool, Bool, Bool]` | Opaque |
| `debug_dumpBlock` | ReadState | U | Hi | Idem, Priv | `[BlockTag]` | Opaque |
| `debug_executionWitness` | ReadState | H | Me | Idem, Priv | `[BlockId]` | Opaque |
| `debug_setHead` | NodeMaintenance | L | Cr | Mut, Priv | `[Quantity64]` | Null |
| `debug_chaindbCompact` | NodeMaintenance | U | Cr | Mut, Priv | `[]` | Null |
| `debug_clearTxpool` | NodeMaintenance | L | Cr | Mut, Priv | `[]` | Null |
| `debug_setTrieFlushInterval` | NodeMaintenance | L | Cr | Mut, Priv | `[String]` | Null |
| `debug_cpuProfile`, `debug_goTrace`, `debug_blockProfile`, `debug_mutexProfile` | NodeAdmin | H | Cr | Priv, FS | `[String, JsonUInt]` | Null |
| `debug_startCPUProfile`, `debug_startGoTrace`, `debug_writeMemProfile`, `debug_writeBlockProfile`, `debug_writeMutexProfile` | NodeAdmin | H | Cr | Priv, FS | `[String]` | Null |
| `debug_stopCPUProfile`, `debug_stopGoTrace` | NodeAdmin | L | Cr | Priv, FS | `[]` | Null |
| `debug_setGCPercent`, `debug_setMemoryLimit`, `debug_setBlockProfileRate`, `debug_setMutexProfileFraction` | NodeAdmin | L | Cr | Mut, Priv | `[JsonInt]` | Opaque |
| `debug_verbosity` | NodeAdmin | L | Cr | Mut, Priv | `[JsonInt]` (raising verbosity can fill the disk) | Null |
| `debug_vmodule` | NodeAdmin | L | Cr | Mut, Priv | `[String]` | Null |
| `debug_freeOSMemory` | NodeAdmin | L | Cr | Mut, Priv | `[]` | Null |
| `debug_stacks`, `debug_memStats`, `debug_gcStats` | NodeAdmin | L | Hi | Priv, Pvy | `[Opaque?]` | Opaque |
| `debug_dbGet`, `debug_dbAncient`, `debug_dbAncients`, `debug_chaindbProperty` | NodeAdmin | M | Hi | Priv, Pvy | `[Opaque?, Opaque?]` | Opaque |
| `debug_preimage` | ReadState | L | Me | Idem, Priv | `[Hash32]` | Data |
| `debug_printBlock` | QueryBlocks | M | Me | Idem, Priv | `[JsonUInt]` | String |
| `debug_getModifiedAccountsByNumber` | ReadState | U | Hi | Idem, Priv | `[JsonUInt, JsonUInt?]` | AddressArray |
| `debug_getModifiedAccountsByHash` | ReadState | U | Hi | Idem, Priv | `[Hash32, Hash32?]` | AddressArray |
| `debug_getAccessibleState` | ReadState | M | Me | Idem, Priv | `[BlockTag, BlockTag]` | Quantity |
| `debug_getTrieFlushInterval` | NodeAdmin | L | Me | Idem, Priv | `[]` | String |
| `admin_nodeInfo` | NodeAdmin | L | Hi | Priv, Pvy | `[]` | Opaque |
| `admin_peers` | NodeAdmin | L | Hi | Priv, Pvy | `[]` | Opaque |
| `admin_datadir` | NodeAdmin | L | Hi | Priv, Pvy | `[]` | String |
| `admin_addPeer` | NodeAdmin | L | Cr | Mut, Priv | `[String]` | Bool |
| `admin_removePeer` | NodeAdmin | L | Cr | Mut, Priv | `[String]` | Bool |
| `admin_addTrustedPeer` | NodeAdmin | L | Cr | Mut, Priv | `[String]` | Bool |
| `admin_removeTrustedPeer` | NodeAdmin | L | Cr | Mut, Priv | `[String]` | Bool |
| `admin_startHTTP`, `admin_startRPC` | NodeAdmin | L | Cr | Mut, Priv | `[Opaque?, Opaque?, Opaque?, Opaque?, Opaque?]` | Bool |
| `admin_startWS` | NodeAdmin | L | Cr | Mut, Priv | `[Opaque?, Opaque?, Opaque?, Opaque?]` | Bool |
| `admin_stopHTTP`, `admin_stopRPC`, `admin_stopWS` | NodeAdmin | L | Cr | Mut, Priv | `[]` | Bool |
| `admin_exportChain` | NodeMaintenance | U | Cr | Mut, Priv, FS | `[String, JsonUInt?, JsonUInt?]` | Bool |
| `admin_importChain` | NodeMaintenance | U | Cr | Mut, Priv, FS | `[String]` | Bool |
| `miner_setExtra` | Mining | L | Cr | Mut, Priv | `[String]` | Bool |
| `miner_setGasPrice` | Mining | L | Cr | Mut, Priv | `[Quantity256]` | Bool |
| `miner_setGasLimit` | Mining | L | Cr | Mut, Priv | `[Quantity64]` | Bool |
| `trace_call` | Trace | H | Me | Idem, Sim, NS | `[CallObject, TraceTypes, BlockId?]` | Trace |
| `trace_callMany` | Trace | U | Hi | Idem, Sim, NS | `[Opaque, BlockId?]` | Trace |
| `trace_rawTransaction` | Trace | H | Me | Idem, NS | `[RawTransaction, TraceTypes]` | Trace |
| `trace_replayTransaction` | Trace | H | Me | Idem, NS | `[Hash32, TraceTypes]` | Trace |
| `trace_replayBlockTransactions` | Trace | U | Hi | Idem, NS | `[BlockId, TraceTypes]` | Trace |
| `trace_block` | Trace | U | Hi | Idem, NS | `[BlockId]` | Trace |
| `trace_filter` | Trace | U | Hi | Idem, NS | `[Opaque]` | Trace |
| `trace_get` | Trace | M | Me | Idem, NS | `[Hash32, Opaque]` | Trace |
| `trace_transaction` | Trace | H | Me | Idem, NS | `[Hash32]` | Trace |

**Subscription-kind descriptors** (F32). geth dispatches `<ns>_subscribe` by its first param. Each kind is a descriptor named `<ns>_subscribe:<kind>`, with its own intent, risk, flags, options schema and notification result schema:

| Descriptor | Intent | Risk | Flags | Options (second param) | Notification result |
| --- | --- | --- | --- | --- | --- |
| `eth_subscribe:newHeads` | Subscribe | Lo | St, WS | none | Header |
| `eth_subscribe:logs` | Subscribe | Me | St, WS | `FilterObject` (required by geth; no block range) | Log |
| `eth_subscribe:newPendingTransactions` | Subscribe | Me | St, WS, Pvy | `Bool?` (full transactions) | Hash, or Transaction when true |
| `eth_subscribe:syncing` | Subscribe | Lo | St, WS | none | SyncStatus |
| `eth_subscribe:transactionReceipts` | Subscribe | Me | St, WS | `Opaque?` (at most 200 hashes in geth) | Receipt |
| `debug_subscribe:traceChain` | Trace | Cr | St, WS, Priv | `[BlockTag, BlockTag, TraceConfig?]` after the kind | Trace |
| `admin_subscribe:peerEvents` | NodeAdmin | Hi | St, WS, Priv, Pvy | none | Opaque |

geth exposes `debug_traceChain` and `admin_peerEvents` only through these subscription forms; calling them directly returns "method not found".

## Appendix B: Known-key tables

All keys are matched exactly first, then by Go fold (§6.3). The "fold risk" column marks keys containing `s` or `k`, which can also be spelled with `ſ` or `K`.

| Object | Keys | Fold risk (`s`/`k`) |
| --- | --- | --- |
| Envelope | `jsonrpc`, `id`, `method`, `params`, `result`, `error` | `jsonrpc`, `params` |
| Error object | `code`, `message`, `data` | `message` |
| Call object (F14) | `from`, `to`, `gas`, `gasPrice`, `maxFeePerGas`, `maxPriorityFeePerGas`, `maxFeePerBlobGas`, `value`, `nonce`, `data`, `input`, `accessList`, `chainId`, `blobVersionedHashes`, `blobs`, `commitments`, `proofs`, `authorizationList`, `type` | `gas`, `gasPrice`, `maxFeePerGas`, `maxPriorityFeePerGas`, `maxFeePerBlobGas`, `accessList`, `blobVersionedHashes`, `blobs`, `commitments`, `proofs`, `authorizationList` |
| Filter object | `fromBlock`, `toBlock`, `blockHash`, `address`, `topics` | all |
| Block-id object | `blockNumber`, `blockHash`, `requireCanonical` | `blockNumber`, `blockHash` |
| Access-list entry | `address`, `storageKeys` | both |
| Authorisation (F26) | `chainId`, `address`, `nonce`, `yParity`, `r`, `s` | `address`, `s` |
| State-override account (F24) | `balance`, `nonce`, `code`, `state`, `stateDiff`, `movePrecompileToAddress` | `state`, `stateDiff`, `movePrecompileToAddress` |
| Block overrides (F23) | `number`, `difficulty`, `time`, `gasLimit`, `feeRecipient`, `prevRandao`, `baseFeePerGas`, `blobBaseFee`, `beaconRoot`, `withdrawals` | `gasLimit`, `baseFeePerGas`, `blobBaseFee`, `withdrawals` |
| Withdrawal | `index`, `validatorIndex`, `address`, `amount` | `address` |
| Simulate payload (F23) | `blockStateCalls`, `traceTransfers`, `validation`, `returnFullTransactions` | `blockStateCalls`, `traceTransfers`, `returnFullTransactions` |
| Simulate block | `blockOverrides`, `stateOverrides`, `calls` | all |
| Typed-data root | `types`, `primaryType`, `domain`, `message` | `types`, `message` |
| Typed-data type member | `name`, `type` | none |
| Typed-data domain | `name`, `version`, `chainId`, `verifyingContract`, `salt` | `version`, `salt` |
| Subscription notification params | `subscription`, `result` | `subscription`, `result` |
| Trace config (F33; untagged in geth, so matched case-insensitively there) | `tracer`, `timeout`, `tracerConfig`, `enableMemory`, `disableStack`, `disableStorage`, `enableReturnData`, `limit`, `overrides` | `disableStack`, `disableStorage`, `overrides` |
| Trace-call config | Trace config keys plus `stateOverrides`, `blockOverrides`, `txIndex` | as above, plus `stateOverrides`, `blockOverrides` |

geth `BlockOverrides` and `simOpts` have no JSON tags, so geth matches their Go field names case-insensitively (F23). Under the `Geth` dialect, case variants of these keys are therefore not ambiguous.

`type` in the call object is extracted, but it is never a security input. geth ignores it (F14); other nodes [U].

## Appendix C: References

| Reference | Subject |
| --- | --- |
| JSON-RPC 2.0 | Envelope, batch and error semantics |
| RFC 8259, RFC 2119, RFC 6455 | JSON; requirement keywords; WebSocket |
| EIP-55, EIP-155, EIP-191, EIP-2 | Checksums; replay protection; signed data; low-s |
| EIP-1474, EIP-1898 | Error codes; block-id object |
| EIP-1559, EIP-2718, EIP-2930 | Fee market; typed transactions; access lists |
| EIP-4844, EIP-7594 | Blob transactions; PeerDAS wrapper |
| EIP-7702 | Set-code authorisations |
| EIP-712, EIP-2612 | Typed data; permits |
| EIP-5792, EIP-7910, EIP-7966 | `wallet_sendCalls`; `eth_config`; `eth_sendRawTransactionSync` |
| OpenTelemetry semantic conventions (RPC) | Activity attributes |

## Appendix D: Unverified claims register

Removed from this document. The register of unverified claims is not published.

## Appendix E: Change log

Removed from this document. The change history is not published.

## Appendix F: Normative enumerations

Values are stable once 1.0 ships. For status enums, **a lower value means higher precedence** (§6.8). A value or enumeration marked with a phase in a comment (Draft 0.8 additions) arrives in that phase; every other one ships in P1 (§4.2).

```csharp
public enum RpcProtocol : byte { Unknown = 0, Evm = 1, Solana = 2 }
public enum RpcDirection : byte { ClientToServer = 1, ServerToClient = 2 }
public enum RpcTransportKind : byte { None = 0, Http = 1, WebSocket = 2 }
public enum RpcMessageKind : byte { Invalid = 0, Request = 1, Notification = 2, Response = 3, ErrorResponse = 4, ServerNotification = 5 }
public enum RpcIdKind : byte { None = 0, Null = 1, Integer = 2, Number = 3, String = 4 }
public enum RpcValueKind : byte { None = 0, Params = 1, Result = 2, Error = 3 }
public enum RpcParamsShape : byte { Absent = 0, Null = 1, Array = 2, Object = 3, Scalar = 4 }
public enum RpcTokenKind : byte { None = 0, String = 1, Number = 2, True = 3, False = 4, Null = 5, Object = 6, Array = 7 }

public enum RpcParseStatus : byte
{
    Success = 0,
    PayloadEmpty = 1, PayloadTooLarge = 2, PayloadTooLong = 3, PayloadTruncated = 4, PayloadTimeout = 5, ResourceExhausted = 6, PayloadAborted = 7,
    BomNotAllowed = 10, InvalidUtf8 = 11, InvalidJson = 12, DepthExceeded = 13,
    InvalidRoot = 20, EmptyBatch = 21, BatchTooLarge = 22, TrailingContent = 23,
    InvalidItem = 30, MixedBatch = 31, DuplicateId = 32,
}

public enum RpcMessageStatus : byte
{
    Success = 0,
    NotAnObject = 1, TooManyMembers = 2, KeyTooLong = 3, InvalidEscape = 4, DuplicateMember = 5, FoldedMemberName = 6,
    UnknownMember = 7, MissingJsonRpc = 8, InvalidJsonRpc = 9,
    InvalidId = 10, IdTooLong = 11, NullId = 12, IdNotIntegral = 13,
    MissingMethod = 14, InvalidMethod = 15, MethodTooLong = 16, MethodNotAscii = 17, MethodEscaped = 18, MethodFoldVariant = 19,
    InvalidParamsShape = 20, ParamsLimitExceeded = 21, TooFewParams = 22, TooManyParams = 23,
    DuplicateKey = 24, FoldVariantKey = 25, UnknownKey = 26, EscapedValue = 27, InvalidValue = 28, InputDataMismatch = 29,
    NestedLimitExceeded = 30, TooManyFields = 31, ArenaExhausted = 32, ForbiddenMember = 33, NonAsciiKey = 34,
    InvalidResponseShape = 40, InvalidErrorObject = 41, UnexpectedServerNotification = 42,
}

[Flags] public enum RpcEnvelopeFlags : uint { None = 0, BomStripped = 1, Borrowed = 2, Rewritten = 4, ContentTypeUnexpected = 8 }

[Flags] public enum RpcMessageFlags : ulong
{
    None = 0,
    Notification = 1UL << 0, JsonRpcMissing = 1UL << 1, UnknownMembers = 1UL << 2, MethodEscaped = 1UL << 3,
    MethodFoldVariant = 1UL << 4, MethodNotAscii = 1UL << 5, ParamsNull = 1UL << 6, ParamsNotExtracted = 1UL << 7,
    ExtraParams = 1UL << 8, OpaqueParams = 1UL << 9, UnknownKeys = 1UL << 10, KeyFoldVariant = 1UL << 11,
    EscapedValue = 1UL << 12, GrammarLenient = 1UL << 13, HexPrefixUpper = 1UL << 14, InputDataBothPresent = 1UL << 15,
    IdNull = 1UL << 16, IdNotIntegral = 1UL << 17, DuplicateIdInBatch = 1UL << 18, DeferredExtraction = 1UL << 19,
    ToNull = 1UL << 20, WebSocketOnlyOverHttp = 1UL << 21, TypedDataPresent = 1UL << 22, TypedDataLegacy = 1UL << 23,
    TypedDataExtraMessageFields = 1UL << 24, TypedDataImpreciseNumber = 1UL << 25, JsonRpcInvalid = 1UL << 26,
    MissingParams = 1UL << 27, ParamsScalar = 1UL << 28, TypedDataChainIdString = 1UL << 29, TypedDataNoChainId = 1UL << 30,
    TypedDataNoVerifyingContract = 1UL << 31,
    UpstreamTruncated = 1UL << 32, ResultOrErrorNull = 1UL << 33, UpstreamBatchRejected = 1UL << 34, Mutated = 1UL << 35,
    LocallyAnswered = 1UL << 36, TypedDataDomainPrimary = 1UL << 37, CustomTracer = 1UL << 38, TraceTimeoutOverride = 1UL << 39,
    AuthorizationAnyChain = 1UL << 40, TenantBoundId = 1UL << 41, OpaqueFoldDuplicate = 1UL << 42, ErrorCodeInvalid = 1UL << 43,
    ErrorMessageMissing = 1UL << 44, DuplicateKeysInResult = 1UL << 45, ServerNotificationOverHttp = 1UL << 46,
    TraceOutputUnbounded = 1UL << 47, TraceChainOverride = 1UL << 48,   // P3
}

// Flag definitions that are not self-explanatory:
// GrammarLenient  – Permissive accepted a value that failed its grammar (the fact is Invalid).
// TypedDataPresent – the message has a TypedData param (set even when parsing it failed).
// MissingParams / ParamsScalar / JsonRpcInvalid – Permissive tolerated the deviation named.
// TraceOutputUnbounded – the struct logger runs (tracer absent) with limit absent or 0 (§9.4).
// TraceChainOverride – the trace config carries overrides (§9.4).

public enum RpcIntent : byte
{
    Unknown = 0, Metadata = 1, NetworkInfo = 2, ReadState = 3, QueryBlocks = 4, QueryTransactions = 5, QueryReceipts = 6,
    QueryLogs = 7, FeeEstimate = 8, Simulate = 9, Subscribe = 10, Unsubscribe = 11, ManageFilters = 12,
    SubmitTransaction = 13, Sign = 14, AccountManagement = 15, Mempool = 16, Trace = 17, NodeAdmin = 18,
    NodeMaintenance = 19, Mining = 20, ConsensusEngine = 21, Wallet = 22, ServerPush = 23,
}
public enum RpcCost : byte { Low = 1, Medium = 2, High = 3, Unbounded = 4 }
public enum RpcRiskLevel : byte { Low = 1, Medium = 2, High = 3, Critical = 4 }

[Flags] public enum RpcMethodFlags : uint
{
    None = 0, Mutating = 1 << 0, SubmitsTransaction = 1 << 1, UsesNodeKeys = 1 << 2, Signing = 1 << 3,
    MayContainSecrets = 1 << 4, Privileged = 1 << 5, PrivacySensitive = 1 << 6, FileSystemAccess = 1 << 7,
    Stateful = 1 << 8, RequiresWebSocket = 1 << 9, Idempotent = 1 << 10, Simulation = 1 << 11,
    Deprecated = 1 << 12, NonStandard = 1 << 13, WalletOnly = 1 << 14, ProviderExtension = 1 << 15, Unlisted = 1 << 16,
}

public enum RpcParamKind : byte
{
    Opaque = 0, Address = 1, Quantity64 = 2, Quantity256 = 3, QuantityOrDecimal = 4, JsonUInt = 5, JsonInt = 6,
    Data = 7, Hash32 = 8, StorageSlot = 9, Bool = 10, String = 11, Secret = 12, BlockTag = 13, BlockId = 14,
    StorageSlotArray = 15, Hash32Array = 16, FloatArray = 17, TraceTypes = 18,
    CallObject = 19, FilterObject = 20, StateOverride = 21, BlockOverrides = 22, SimulatePayload = 23, StorageValuesRequest = 24,
    RawTransaction = 25, TypedData = 26, SubscriptionKind = 27, SubscriptionOptions = 28, SubscriptionId = 29, FilterId = 30,
    TraceConfig = 31, TraceCallConfig = 32, SubscriptionNotification = 33,
    // 200..239 reserved for Solana
}

public enum RpcResultSchemaKind : byte
{
    Opaque = 0, Null = 1, Bool = 2, String = 3, Quantity = 4, Data = 5, Hash = 6, Address = 7,
    AddressArray = 8, DataArray = 9, HashArray = 10, Block = 11, Header = 12, Transaction = 13, TransactionArray = 14,
    Receipt = 15, ReceiptArray = 16, Log = 17, LogArray = 18, HashOrLogArray = 19, FeeHistory = 20, AccountProof = 21,
    SyncStatus = 22, AccessListResult = 23, SimulateResult = 24, Trace = 25, FilterId = 26, SubscriptionId = 27, StringArray = 28,
}

public enum RpcFactStatus : byte { NotComputed = 0, Present = 1, Absent = 2, Null = 3, Invalid = 4, NotApplicable = 5, LimitExceeded = 6 /* P3 */ }
public enum RpcFactKind : byte { None = 0, Address = 1, UInt256 = 2, Hash32 = 3, Selector = 4, UInt64 = 5, ArenaRange = 6 }
public enum RpcDisposition : byte { Undecided = 0, Forward = 1, Reject = 2, RespondLocally = 3, Drop = 4 }
public enum RpcResponseAction : byte { Continue = 0, ReplaceResult = 1, ReplaceError = 2, DropNotification = 3 }
public enum RpcWriteStatus : byte { Success = 0, ResourceExhausted = 1, InvalidState = 2, InvalidArgument = 3, NotCanonicalisable = 4 }
public enum ForwardBody : byte { ProfileDefault = 0, Raw = 1, Canonical = 2 }
public enum ForwardIdMode : byte { Rewrite = 0, Preserve = 1 }
public enum UpstreamErrorPolicy : byte { Sanitise = 0, PassThrough = 1, Replace = 2 }
public enum RpcInterceptorFailurePolicy : byte { FailClosed = 0, Ignore = 1 }
public enum RpcBackpressurePolicy : byte { Disconnect = 0, TerminateSubscription = 1, DropNotifications = 2 }
public enum RpcDrainStatus : byte { Success = 0, RateTooLow = 1, DestinationFaulted = 2, Cancelled = 3 }   // P5 (§5.9)
public enum RpcDialect : byte { Unknown = 0, Geth = 1, Nethermind = 2, Reth = 3, Erigon = 4, Besu = 5 }
public enum EvmTypedDataStatus : byte { Success = 0, NotApplicable = 1, InvalidDocument = 2, InvalidTypes = 3, InvalidDomain = 4, InvalidMessage = 5, LimitExceeded = 6, Legacy = 7 }
public enum EvmEnumeratorStatus : byte { Success = 0, Ended = 1, InvalidElement = 2 }
public enum EvmTypedDataKind : byte
{
    Unrecognised = 0, Erc2612Permit = 1, DaiPermit = 2, Permit2Single = 3, Permit2Batch = 4, Permit2TransferFrom = 5,
    Permit2BatchTransferFrom = 6, Permit2WitnessTransferFrom = 7, Permit2BatchWitnessTransferFrom = 8,
}

public enum RpcCorrelationStatus : byte
{
    Success = 0, NotApplicable = 1, Mismatch = 2, Ambiguous = 3, UnexpectedBody = 4, ShapeMismatch = 5,
    UpstreamBatchRejected = 6, RegistryMismatch = 7,
}

public enum RpcTransportStatus : byte
{
    Success = 0, Cancelled = 1, Timeout = 2, ConnectFailed = 3, TlsFailed = 4, AuthenticationFailed = 5,
    HttpStatusError = 6, ResponseTooLarge = 7, ResponseTruncated = 8, InvalidResponse = 9, CorrelationFailed = 10,
    UnexpectedBody = 11, ConnectionClosed = 12, Backpressure = 13, ResourceExhausted = 14, InterceptorFailed = 15,
    OutcomeUnknown = 16, NotSupported = 17, InvalidState = 18,
}

public enum EvmViewStatus : byte { Success = 0, Null = 1, WrongKind = 2, InvalidShape = 3, DuplicateKey = 4, InvalidValue = 5, DepthExceeded = 6 }
public enum EvmRawTransactionStatus : byte
{
    Success = 0, NotApplicable = 1, InvalidHex = 2, UnsupportedType = 3, MalformedWrapper = 4, SidecarMismatch = 5,
    MalformedTransaction = 6, ArenaExhausted = 7,
}
public enum EvmSigningHashStatus : byte { Success = 0, NotDecoded = 1, UnsupportedType = 2, InvalidSignature = 3, ArenaExhausted = 4 }

public enum RpcEventLevel : byte { Trace = 0, Debug = 1, Information = 2, Warning = 3, Error = 4, Critical = 5 }
public enum RpcEventCategory : ushort
{
    None = 0, Ingest = 1 << 0, Parse = 1 << 1, Classification = 1 << 2, Disposition = 1 << 3, Transport = 1 << 4,
    Correlation = 1 << 5, WebSocket = 1 << 6, Subscription = 1 << 7, Pipeline = 1 << 8, Resources = 1 << 9,
    Diagnostics = 1 << 10, Consumer = 1 << 15,
}
public enum RpcStatusKind : byte { None = 0, Parse = 1, Message = 2, Transport = 3, Correlation = 4, WebSocketClose = 5, View = 6 }
```

`RpcResultSchema` is a record holding `RpcResultSchemaKind Kind`, `bool Nullable` and `int MaxDepth`.

`RpcSubscriptionInfo` is a record holding the namespace, kind, subscribe and unsubscribe method names, the notification method name, the options `RpcParamSchema`, and the notification `RpcResultSchema`.

`RpcDialectInfo` is a record holding the dialect, its relaxations and `VerifiedAgainst` (node name, version and, pending, the toolchain: "geth v1.17.10, Go 1.26 encoding/json (v1)" for `Geth`).
