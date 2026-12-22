# Parsing requests

This guide covers the request parser in version 0.1.0 (`src/EccentricWare.Web3.RPC/Parsing/RpcParser.cs`). Checked against the source at version 0.1.0. The code is authoritative. Section numbers (§) refer to the [design specification](../design-spec.md). Items marked "from Pn" exist only in the specification and arrive in phase n. The response parser (`TryParseResponse`, `ParseResponseAsync`) is from P5.

## Pipeline

```mermaid
flowchart TD
  span["TryParseRequest(ReadOnlySpan)"] --> copy["Length check, rent, copy once"]
  seq["TryParseRequest(ReadOnlySequence)"] --> copy
  mem["TryParseRequestBorrowed(ReadOnlyMemory)"] --> attach["Length check, read in place, flag Borrowed"]
  str["ParseRequestAsync(Stream)"] --> grow["Progressive read under time limits"]
  copy --> ingest{"Ingest status"}
  attach --> ingest
  grow --> ingest
  ingest -- "1 to 7" --> noenv["default envelope; events 1005, 1006, 1001, 1004"]
  ingest -- Success --> limit{"Over MaxPayloadBytes?"}
  limit -- yes --> large["PayloadTooLarge"]
  limit -- no --> empty{"Only whitespace after an optional BOM?"}
  empty -- yes --> pempty["PayloadEmpty, default envelope"]
  empty -- no --> bom{"Leading BOM?"}
  bom -- "yes, AllowLeadingBom false" --> bomna["BomNotAllowed"]
  bom -- "no, or stripped with BomStripped" --> utf8{"Utf8.IsValid over the whole body?"}
  utf8 -- no --> badutf8["InvalidUtf8"]
  utf8 -- yes --> tok["JsonTokenizer: one pass, every token, MaxDepth"]
  tok -. "syntax error" .-> syn["InvalidJson or DepthExceeded"]
  tok --> root{"Root token"}
  root -- scalar --> invroot["InvalidRoot"]
  root -- object --> msg["Message walk"]
  root -- array --> batch["Batch walk: objects through the message walk, other items NotAnObject"]
  batch -- "no items" --> emptyb["EmptyBatch"]
  batch -- "item MaxBatchItems + 1" --> toolarge["BatchTooLarge"]
  msg --> trail{"Only whitespace after the root?"}
  batch --> trail
  trail -- no --> trailing["TrailingContent"]
  trail -- "yes, batch" --> checks["Batch checks: DuplicateId, MixedBatch, InvalidItem; ResourceExhausted if the batch-id buffer is refused"]
  trail -- "yes, single" --> out["Payload status, message statuses, flags"]
  checks --> out
  out --> events["Per message: 2001, 1002, 1003; then 1006, 1001, 1004"]
```

- The walk (`src/EccentricWare.Web3.RPC/Parsing/RpcRequestWalk.cs` for the payload and batch, `MessageWalk.cs` beside it for one message) has no skip: it walks every value token by token, so every object at every depth gets the member limit and the duplicate check (§6.1).
- When an array `params` precedes `method`, a second tokeniser re-reads the `params` range for the `MaxParams` count and sets `DeferredExtraction`. Extraction itself is from P3.
- Events fire once per payload or message, after the walk, never per token (§13.4).

## Entry points

All four live on `RpcParser`. A parser is immutable and thread-safe: build one per options and registry pair and share it.

| Entry point | Source | Copy | Use when |
| --- | --- | --- | --- |
| `TryParseRequest(ReadOnlySpan<byte>, in RpcParseContext, out RpcEnvelope, out RpcParseError)` | Contiguous bytes | Once, into a pooled buffer | You hold the body in a buffer you will reuse or release |
| `TryParseRequest(in ReadOnlySequence<byte>, ...)` | Segmented bytes, such as a `PipeReader` read | Once, via `CopyTo` | You read with pipelines and do not want to flatten first |
| `TryParseRequestBorrowed(ReadOnlyMemory<byte>, ...)` | Caller-owned memory | None; sets `RpcEnvelopeFlags.Borrowed` | You own a buffer that outlives the envelope and want to skip the copy |
| `ParseRequestAsync(Stream, long? declaredLength, RpcParseContext, CancellationToken)` | A body stream | Progressive read | You read an HTTP body directly; returns `ValueTask<RpcParseResult>` |

Rules for every entry point:

- `RpcParseContext.Protocol` is mandatory. `RpcProtocol.Unknown` or an undefined value throws `ArgumentOutOfRangeException` before any rent or event.
- `ExchangeId = 0` asks the parser for one from `RpcEventHub.NextExchangeId()`.
- The return value always equals `error.Status`. Dispose every valid envelope.
- Input never throws (§7.1). Caller errors throw: a bad protocol, a null stream, a negative declared length, and cancellation of your own token. So do faults outside the input: a stream exception the stream path does not map (see below), or a faulting clock or pool.

Borrowed memory rules (§5.6):

| Rule | Why |
| --- | --- |
| The memory MUST outlive the envelope | The envelope reads it in place until `Dispose` |
| The memory MUST stay unmodified | Otherwise the bytes you forward could differ from the bytes the parser inspected |
| No budget charge for the payload | The pool rents nothing for it; the arena and scratch still charge the budget |

```csharp
RpcParser parser = new(options, new RpcMethodRegistryBuilder().Build());
RpcParseContext context = new(RpcProtocol.Evm, RpcTransportKind.Http);

// Span: copied once, so you may reuse `body` at once.
RpcParseStatus status = parser.TryParseRequest(body, in context, out RpcEnvelope envelope, out RpcParseError error);
using (envelope)
{
    Console.WriteLine($"{status} at {error.Offset}, message {error.MessageIndex}");
}

// Borrowed: no copy. Keep `body` alive and unmodified until the envelope is disposed.
_ = parser.TryParseRequestBorrowed(body, in context, out RpcEnvelope borrowed, out _);
borrowed.Dispose();

// Stream: only cancellation of your own token throws.
RpcParseResult result = await parser.ParseRequestAsync(stream, contentLength, context, requestAborted);
using RpcEnvelope fromStream = result.Envelope;
```

Disposing a `default` envelope does nothing, so `using` is safe on every outcome.

## The stream path

`ParseRequestAsync` reads through `src/EccentricWare.Web3.RPC/Ingest/StreamReadOperation.cs`. The body MUST end with a zero-length read, as HTTP body streams do. Defaults and ranges for the options named below are in [configuration.md](configuration.md#rpcingestoptions).

| Concern | Behaviour |
| --- | --- |
| First buffer | `min(declared ?? InitialBufferBytes, TrustDeclaredLengthUpTo)`, capped at the limit |
| Growth | When the probe returns a byte, double the buffer, capped at the limit (`declaredLength` if given, else `MaxPayloadBytes`). The old buffer is cleared and returned |
| One-byte probe | Whenever the buffer is full, read one byte into the state's own `byte[1]`. No byte: the body ended. A byte below the limit: grow and keep it. A byte at the limit: `PayloadTooLarge` (at `MaxPayloadBytes`) or `PayloadTooLong` (at a lower declared length) |
| Declared length above `MaxPayloadBytes` | `PayloadTooLarge` at offset 0, before any read or rent |
| More bytes than declared | `PayloadTooLong` |
| Fewer bytes than declared | `PayloadTruncated` |
| `MaxReadDuration` | `PayloadTimeout`. Applies until the body ends |
| `MinDataRateBytesPerSecond` after `DataRateGracePeriod` | Checked two ways: the average since the start, and a sliding 2 s window in 250 ms steps. Each window closing after the grace period must hold `MinDataRateBytesPerSecond × 2 s` bytes. A burst then a stall breaches about 2 s after the last bytes. The check stops once the body ends; 0 disables it |
| Stream faults | `IOException`, `InvalidDataException`, a stray `OperationCanceledException`, or a non-empty `AggregateException` of only those give `PayloadAborted` (`PayloadTimeout` once the deadline has fired). Any other exception, or an empty or mixed aggregate, propagates |
| Stream ignores cancellation | The read completes with `PayloadTimeout` at the deadline. The buffer is quarantined: it stays rented and charged to the budget, and the state stays out of the pool, until the late read returns or the state's finaliser runs. Timer and cancellation callbacks act only on the read they were armed for |
| Caller cancellation | Throws `OperationCanceledException` when awaited, even when the stream ignores it. No other cancellation throws |

Every ingest failure (statuses 1 to 7) returns a `default` envelope. Await the `ValueTask` exactly once.

## Invariants

Profiles and dialects never relax these (§6.4). "Partly" names the part that 0.1.0 enforces.

| # | Rejects | Status | In 0.1.0 |
| --- | --- | --- | --- |
| I1 | Invalid UTF-8 anywhere in the body | `InvalidUtf8` (payload) | Yes |
| I2 | Anything other than RFC 8259 JSON | `InvalidJson` (payload) | Yes |
| I3 | Non-whitespace after the root | `TrailingContent` (payload) | Yes |
| I4 | Any breached limit | Per limit, see [configuration.md](configuration.md#rpcparserlimits) | Partly: map entries and fields from P3, nested documents from P4, injected JSON and the depth ceiling from P5 |
| I5 | Two members of any object equal after unescaping | `DuplicateMember` (message object), `DuplicateKey` (other objects) | Yes, at every depth |
| I6 | A message member that folds to `jsonrpc`, `id`, `method`, `params`, `result` or `error` without being identical | `FoldedMemberName` | Yes |
| I7 | Fold-equal keys in a validated object; map keys that decode to the same value | `DuplicateKey` | From P3: 0.1.0 has no validated objects. Fold-equal keys in opaque regions follow a profile option instead (see below) |
| I8 | An invalid escape in a member name or an interpreted string | `InvalidEscape` | Yes for member names, `jsonrpc`, `id` and `method`; validated values from P3 |
| I9 | `method` not a non-empty string; `id` not a string, number or `null` | `InvalidMethod`, `InvalidId` | Yes; `"method":""` fails in every profile |
| I10 | A batch mixing request-shaped and response-shaped items | `MixedBatch` (payload) | Yes |
| I11 | EVM `data` and `input` both non-null with different bytes | `InputDataMismatch` | From P3 |
| I12 | A request-direction message without `method`, or with `result` or `error` | `MissingMethod`, `ForbiddenMember` | Yes |
| I13 | Under `RpcDialect.Unknown`, a non-ASCII byte in an envelope or validated-object key | `NonAsciiKey` | Yes for envelope keys; validated objects from P3 |

## Duplicate and fold-variant keys

Go's `encoding/json` matches keys to struct fields case-insensitively, and its fold also maps `ſ` (U+017F) to `s` and `K` (Kelvin sign, U+212A) to `k`. geth therefore reads `"Method"` or `"jſonrpc"` as a known member, so the library treats fold-equal keys as the same key (§6.3).

| Object | Exact duplicate (after unescaping) | Fold-equal only |
| --- | --- | --- |
| Message object | `DuplicateMember`, every profile. A second `id` hides both ids | Fold of a known member: `FoldedMemberName`. Two unknown names: only the unknown-member rule applies |
| Any nested object (all opaque in 0.1.0) | `DuplicateKey`, every profile | Flag `OpaqueFoldDuplicate` in every profile; also `DuplicateKey` when `AllowOpaqueFoldDuplicates` is false, as in `Strict` |
| Validated objects and map keys | From P3 | From P3 |

- Keys compare after unescaping: `"/"` and `"\/"` are duplicates. A key longer than `MaxKeyBytes` gives `KeyTooLong`, and the walk stores no later key of that message.
- Non-ASCII key bytes: `Unknown` rejects every byte at or above 0x80 in an envelope key (`NonAsciiKey`). `Geth` accepts only `ſ` and `K`.

## Batches

| Case | Outcome |
| --- | --- |
| `[]` | `EmptyBatch`, no messages |
| More than `MaxBatchItems` items | `BatchTooLarge` at item `MaxBatchItems + 1`. The walk tokenises nothing after it, and drops the walked messages. I1 still covers the whole body |
| A non-object or `null` item | A message with `NotAnObject`, no id |
| An item fails and its isolation option is false | `InvalidItem`; `error.MessageIndex` names the first such item |
| Request-shaped (`method`, no `result` or `error`) and response-shaped (`result` or `error`) items together | `MixedBatch` in every profile; in `Strict` the failing response-shaped item makes `InvalidItem`, which outranks it. A batch of response-shaped items only fails item by item |
| Two exposed ids equal by value | `DuplicateIdInBatch` on each in every profile; `DuplicateId` when `AllowDuplicateBatchIds` is false |

Ids compare by value: `1`, `1.0` and `1e0` are equal, strings compare after unescaping, `null` equals `null`, and a string never equals a number. Only exposed ids take part.

Isolation options:

| Option | Governs | `Strict` | `Compatible`, `Permissive` |
| --- | --- | --- | --- |
| `IsolateNonObjectBatchItems` | `NotAnObject` items | false: payload `InvalidItem` | true: failure stays on the item |
| `IsolateFailingBatchItems` | Object items failing any other check | false: payload `InvalidItem` | true: failure stays on the item |

For `InvalidItem`, `MixedBatch` and `DuplicateId` the envelope keeps every item, so `RpcErrorWriter` can answer each one (§6.7).

## Status precedence

- Syntax errors (`InvalidUtf8`, `InvalidJson`, `DepthExceeded`) report their position; the walk stops there.
- Otherwise the walk records every fault and reports the lowest numeric value: `RpcParseStatus` for the payload, `RpcMessageStatus` for a message. Message ties go to the lowest offset (§6.8).
- Ingest applies the same rule, but a stream read stops at the first breach it sees.

| Both apply | Reported |
| --- | --- |
| Whitespace-only body with a BOM in `Strict` | `PayloadEmpty` (1), not `BomNotAllowed` (10) |
| `[]` followed by junk | `EmptyBatch` (21), not `TrailingContent` (23) |
| `Strict` batch mixing request and response items | `InvalidItem` (30), not `MixedBatch` (31) |
| Item with `result` and no `method` | `MissingMethod` (14), not `ForbiddenMember` (33) |
| Unknown non-ASCII member in `Strict` | `UnknownMember` (7), not `NonAsciiKey` (34) |

Compare statuses for equality only; their order carries no other meaning.

## Payload and message statuses

| Level | Type | Read from | Envelope |
| --- | --- | --- | --- |
| Payload: ingest (1 to 7) | `RpcParseStatus` | Return value, `error.Status`, `RpcParseResult.Status` | `default` |
| Payload: walk (10 to 23) | `RpcParseStatus` | As above, and `RpcEnvelope.Status` | Valid, `Count` 0, no ids; dispose it |
| Payload: batch (30 to 32) | `RpcParseStatus` | As above | Valid, every item kept |
| Message | `RpcMessageStatus` | `envelope[i].Status`, `GetMessageError(i)` (status and offset) | Valid |

`PayloadEmpty` and `ResourceExhausted` always come with a `default` envelope, including when the walk finds them (a whitespace-only body, a refused batch-id table). A single failed message leaves the payload at `Success` in every profile, `Strict` included. Check both levels (§15.3).

## Failed messages

A message whose status is not `Success` is stored cleared. A decoy such as `{"method":"eth_blockNumber","method":"debug_setHead"}` therefore exposes nothing a node might run.

| Exposes nothing | Keeps |
| --- | --- |
| `MethodRange`, `ValueRange`, `ParamsShape` (`Absent`), `ValueKind` (`None`) | `Range`: raw bytes for logs only; may hold the decoy |
| `GetMethodName` (empty), `GetFields` (empty), `TryGetField` and `TryGetParam` (false) | `Flags` (never the method name) |
| Classification: `MethodId` none, `Unlisted`, `Kind` `Invalid`; no registry lookup | `IdRange`, when its own token was valid |
| Event 2001; 1002 and 1003 carry no method name or excerpt | `GetMessageError` offset |
| `GetDescriptor` (from P2) | |

## Ids

The parser echoes the raw id token byte for byte. `RpcIdKind.Integer` means a JSON integer that fits in `long` (read it with `TryGetIdInt64`); `Number` covers every other numeric form (§7.3).

| Situation | Id exposed |
| --- | --- |
| Payload status from ingest or the walk (1 to 23) | No: no messages |
| Message failed, its own `id` token valid | Yes |
| `id` invalid type, over `MaxIdBytes`, bad escape, or `null` / non-integral when the profile rejects it | No |
| Two `id` members | No (geth takes the last) |
| `id` after `MaxMembersPerObject` was exceeded | No: members past the limit are not read |
| `NotAnObject` item | No |

Writers emit `"id": null` whenever no id is exposed.

## IsPayloadSuccess and AllMessagesSucceeded

`RpcParseResult` (from `ParseRequestAsync`) offers both. With the synchronous overloads, compute them from the status, `envelope.IsValid` and each message.

| State | `Status` | Envelope | `IsPayloadSuccess` | `AllMessagesSucceeded` |
| --- | --- | --- | --- | --- |
| Ingest failure, `PayloadEmpty`, `ResourceExhausted` | 1 to 7 | `default` | false | false |
| Walk failure | 10 to 23 | Valid, empty | false | false |
| Batch rejected (`InvalidItem`, `MixedBatch`, `DuplicateId`) | 30 to 32 | Valid | false | false |
| Single message failed (any profile) | `Success` | Valid | true | false |
| Batch with isolated failures | `Success` | Valid | true | false |
| Every message `Success` | `Success` | Valid, `Count` > 0 | true | true |
| `default(RpcParseResult)` | `Success` | `default` | false | false |

## Is this message forwardable?

0.1.0 has no canonicaliser or forward builder (from P5), so the consumer contract decides. The diagram cites its
rules; the [consumer contract summary](proxy-guide.md#consumer-contract-summary) and the package README hold the text. `dialect` is the `Dialect` of the parser options you parsed with. A body forwarded raw is `RpcEnvelope.GetPayload()`, which includes any byte-order mark.

```mermaid
flowchart TD
  r{"TryWriteRejection result Success?"} -- no --> fail["Discard the output; send 500 or 503, or close"]
  r -- yes --> w{"rejected?"}
  w -- yes --> rej["Send its error body; forward nothing"]
  w -- "no: a valid message survives (rule 5)" --> m["Check each message: flags by mask, statuses by equality (rule 8)"]
  m --> s{"Status Success, in a Success payload? (rule 1)"}
  s -- no --> deny["Not allowed: answer it with an error, exposed id or null"]
  s -- yes --> u{"Any RawForwardingUnsafe(dialect) flag? (rule 3)"}
  u -- yes --> deny
  u -- no --> l{"Unlisted and not on your allowlist? (rule 6)"}
  l -- yes --> deny
  l -- no --> i{"An InspectionIncomplete flag your policy does not accept for this method? (rule 7)"}
  i -- yes --> deny
  i -- no --> ok["Allowed"]
  ok --> all{"AllMessagesSucceeded and every message allowed? (rule 2)"}
  deny --> all
  all -- yes --> raw["Forward the body raw"]
  all -- no --> reframe["Re-frame the allowed messages from their Range slices, or reject the payload (rule 4)"]
  rej --> d["Dispose the envelope; until then keep a borrowed payload unmodified (rule 9)"]
  fail --> d
  raw --> d
  reframe --> d
```

In 0.1.0 every `Success` message is `Unlisted` with `OpaqueParams`, so nothing is forwardable until your allowlist and
`OpaqueParams` policy accept it. [errors-and-writers.md](errors-and-writers.md) and [proxy-guide.md](proxy-guide.md)
show policies that do.
