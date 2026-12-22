# Errors and writers

This guide covers how version 0.1.0 turns a failed parse into a JSON-RPC error response: `RpcErrorMapping`, `RpcErrorWriter.TryWriteRejection`, direct use of `RpcErrorWriter` and `RpcBatchWriter`, and `RpcErrorCode`. Checked against the source at version 0.1.0. The code is authoritative; the relevant sections of the [design specification](../design-spec.md) are §6.7, §7.4, §11.1, §11.5 and §11.8. Anything marked "from Pn" exists only in the specification.

All types live in `EccentricWare.Web3.RPC.Writing` (`src/EccentricWare.Web3.RPC/Writing/`). The examples need `using System.Buffers;` plus the `EccentricWare.Web3.RPC`, `.Parsing` and `.Writing` namespaces, and call only the public API of 0.1.0.

## Request flow

```mermaid
sequenceDiagram
    autonumber
    participant C as Client
    participant P as Proxy
    participant R as RpcParser
    participant W as RpcErrorWriter
    participant U as Upstream node
    C->>P: HTTP POST with JSON-RPC body
    P->>R: TryParseRequest(body, context)
    R-->>P: status and envelope
    P->>W: TryWriteRejection(envelope, status, mapping, output)
    W-->>P: result, rejected, httpStatus
    alt result is not Success
        P-->>C: generic 500 or 503, or close (discard output)
    else rejected is true
        P-->>C: httpStatus with output as the body
    else rejected is false
        P->>P: apply the consumer contract
        P->>U: original body, only if every message is Success, allowlisted and raw-safe, with no denied inspection flag
        U-->>P: upstream response
        P-->>C: upstream response, or own errors for a re-framed or rejected body
    end
    Note over P: Dispose the envelope on every path
```

## `RpcErrorMapping`

`RpcErrorMapping` maps every failing status to a code, a message and a suggested HTTP status (§7.4). Codes and HTTP statuses are static and fixed. Only messages can change, through `WithMessages`. Instances are immutable and thread-safe.

| Member | Behaviour |
| --- | --- |
| `Default` | The §7.4 messages below. |
| `GetCode(RpcParseStatus)`, `GetCode(RpcMessageStatus, bool inMemberName)` | Static. Throw `ArgumentOutOfRangeException` for `Success` or an undefined value. |
| `GetMessageUtf8(...)` | Instance. Raw, unescaped UTF-8; the writers escape it. Same exceptions. |
| `GetCode(RpcEnvelope, int index)`, `GetMessageUtf8(RpcEnvelope, int index)` | Static and instance. The code and message for failed message `index`, with the `InvalidEscape` context read from the envelope: what `TryWriteRejection` writes for it. Throw `ArgumentOutOfRangeException` for an index outside the envelope or a `Success` message, and `ObjectDisposedException` for a disposed or `default` envelope. |
| `GetHttpStatus(RpcParseStatus)` | Static. 400, 408, 413 or 503 for the payload rows below, otherwise 200. |
| `GetHttpStatus(RpcMessageStatus)` | Static. Always 200. |
| `BatchRejectedMessageUtf8` | `Batch rejected`, written with -32600 for a valid request in a rejected batch (§6.7). Static: `WithMessages` cannot change it. |
| `UndecidedMessageUtf8` | `Request not processed`, for -32603. Its consumer, the batch merger, arrives from P5. |

The tables below follow `RpcErrorMapping` for every enum value. Numeric values carry precedence (§6.8): a lower value wins.

### Payload statuses (`RpcParseStatus`)

| Status | Value | Code | Message | HTTP |
| --- | --- | --- | --- | --- |
| `PayloadEmpty` | 1 | -32600 | Invalid Request | 400 |
| `PayloadTooLarge` | 2 | -32005 | Limit exceeded | 413 |
| `PayloadTooLong` | 3 | -32005 | Limit exceeded | 413 |
| `PayloadTruncated` | 4 | -32600 | Invalid Request | 400 |
| `PayloadTimeout` | 5 | -32005 | Limit exceeded | 408 |
| `ResourceExhausted` | 6 | -32603 | Internal error | 503 |
| `PayloadAborted` | 7 | -32600 | Invalid Request | 400 |
| `BomNotAllowed` | 10 | -32700 | Parse error | 400 |
| `InvalidUtf8` | 11 | -32700 | Parse error | 400 |
| `InvalidJson` | 12 | -32700 | Parse error | 400 |
| `DepthExceeded` | 13 | -32700 | Parse error | 400 |
| `InvalidRoot` | 20 | -32600 | Invalid Request | 200 |
| `EmptyBatch` | 21 | -32600 | Invalid Request | 200 |
| `BatchTooLarge` | 22 | -32005 | Limit exceeded | 200 |
| `TrailingContent` | 23 | -32700 | Parse error | 400 |
| `InvalidItem` | 30 | -32600 | Invalid Request | 200 |
| `MixedBatch` | 31 | -32600 | Invalid Request | 200 |
| `DuplicateId` | 32 | -32600 | Invalid Request | 200 |

### Message statuses (`RpcMessageStatus`)

Every message status suggests HTTP 200.

| Status | Value | Code | Message |
| --- | --- | --- | --- |
| `NotAnObject` | 1 | -32600 | Invalid Request |
| `TooManyMembers` | 2 | -32005 | Limit exceeded |
| `KeyTooLong` | 3 | -32005 | Limit exceeded |
| `InvalidEscape` | 4 | -32600 in a member name (any depth); -32602 in a value, `method` included | Invalid Request; Invalid params |
| `DuplicateMember` | 5 | -32600 | Invalid Request |
| `FoldedMemberName` | 6 | -32600 | Invalid Request |
| `UnknownMember` | 7 | -32600 | Invalid Request |
| `MissingJsonRpc` | 8 | -32600 | Invalid Request |
| `InvalidJsonRpc` | 9 | -32600 | Invalid Request |
| `InvalidId` | 10 | -32600 | Invalid Request |
| `IdTooLong` | 11 | -32005 | Limit exceeded |
| `NullId` | 12 | -32600 | Invalid Request |
| `IdNotIntegral` | 13 | -32600 | Invalid Request |
| `MissingMethod` | 14 | -32600 | Invalid Request |
| `InvalidMethod` | 15 | -32600 | Invalid Request |
| `MethodTooLong` | 16 | -32005 | Limit exceeded |
| `MethodNotAscii` | 17 | -32600 | Invalid Request |
| `MethodEscaped` | 18 | -32600 | Invalid Request |
| `MethodFoldVariant` | 19 | -32601 | Method not found |
| `InvalidParamsShape` | 20 | -32602 | Invalid params |
| `ParamsLimitExceeded` | 21 | -32005 | Limit exceeded |
| `TooFewParams` | 22 | -32602 | Invalid params |
| `TooManyParams` | 23 | -32602 | Invalid params |
| `DuplicateKey` | 24 | -32602 | Invalid params |
| `FoldVariantKey` | 25 | -32602 | Invalid params |
| `UnknownKey` | 26 | -32602 | Invalid params |
| `EscapedValue` | 27 | -32602 | Invalid params |
| `InvalidValue` | 28 | -32602 | Invalid params |
| `InputDataMismatch` | 29 | -32602 | Invalid params |
| `NestedLimitExceeded` | 30 | -32005 | Limit exceeded |
| `TooManyFields` | 31 | -32005 | Limit exceeded |
| `ArenaExhausted` | 32 | -32005 | Limit exceeded |
| `ForbiddenMember` | 33 | -32600 | Invalid Request |
| `NonAsciiKey` | 34 | -32602 | Invalid params |
| `InvalidResponseShape` | 40 | -32603 | Internal error |
| `InvalidErrorObject` | 41 | -32603 | Internal error |
| `UnexpectedServerNotification` | 42 | -32600 | Invalid Request |

`InvalidEscape` is the only status with two contexts, so the message-status lookups take a required `inMemberName`; pass `false` for every other status. `TryWriteRejection` and event 1002 read the context from the envelope. When you write your own error for a failed message, use the `(RpcEnvelope, int index)` overloads: they read the context too, so an escape in a member name gets -32600 and one in a value gets -32602, exactly as `TryWriteRejection` writes them.

```csharp
// Answers failed message `index` with the code and message TryWriteRejection would write for it (§7.4).
public static RpcWriteStatus AnswerFailed(ref RpcBatchWriter writer, RpcEnvelope envelope, int index, RpcErrorMapping mapping) =>
    writer.TryWriteError(envelope.GetIdToken(index), RpcErrorMapping.GetCode(envelope, index), mapping.GetMessageUtf8(envelope, index));
```

No 0.1.0 code path produces `MethodFoldVariant` (registry, from P2); `TooFewParams`, `TooManyParams`, `FoldVariantKey`, `UnknownKey`, `EscapedValue`, `InvalidValue`, `InputDataMismatch`, `NestedLimitExceeded` or `TooManyFields` (EVM validation, from P3); or the response-side `InvalidResponseShape`, `InvalidErrorObject` and `UnexpectedServerNotification` (from P5).

### Custom messages

```csharp
public static RpcErrorMapping Create() => RpcErrorMapping.Default.WithMessages(
    [KeyValuePair.Create(RpcParseStatus.InvalidJson, "Malformed JSON")],
    [KeyValuePair.Create(RpcMessageStatus.InvalidEscape, "Bad escape")]);
```

`WithMessages` returns a new mapping and leaves the source unchanged. A repeated status keeps its last message. An `InvalidEscape` message applies to both contexts. It throws `ArgumentOutOfRangeException` for a `Success` or undefined key, `ArgumentNullException` for a null message, and `ArgumentException` for a message that is not valid UTF-16.

## `RpcErrorWriter.TryWriteRejection`

```csharp
public static RpcWriteStatus TryWriteRejection(RpcEnvelope envelope, RpcParseStatus status,
    RpcErrorMapping mapping, IBufferWriter<byte> output, out bool rejected, out int httpStatus);
```

Pass exactly what the parser returned, including a `default` envelope after an ingest failure. The method neither disposes nor changes the envelope, and allocates nothing (`src/EccentricWare.Web3.RPC/Writing/RpcErrorWriter.cs`).

| Result | `rejected` | `httpStatus` | `output` | What you do |
| --- | --- | --- | --- | --- |
| `Success` | `true` | 200, 400, 408, 413 or 503 | A complete, non-empty body | Send it with `httpStatus`. Forward nothing. |
| `Success` | `false` | 0 | Untouched | At least one valid request or notification survives. Apply the consumer contract before forwarding (see the example below). |
| `InvalidArgument` | `true` | 0 | Discard; may hold part of a batch | Caller error or unframeable envelope. Send a generic error or close. Forward nothing. |
| `ResourceExhausted` | `true` | 0 | Discard | The output refused the space: a pooled budget refusal, or a short span from a foreign writer. Send 503 or close. Forward nothing. |

**Fail-closed rule.** Any result other than `Success` sets `rejected = true` and `httpStatus = 0`. A caller that branches on `rejected` alone never forwards a payload it could not answer.

`InvalidArgument` covers: a status that does not match the envelope; a `default` envelope with `Success` or an undefined status; a response envelope; a `Success` envelope with no messages; an exposed id that fails the id check; and a non-batch envelope with more than one message. `ArgumentNullException` (null `mapping` or `output`), `ObjectDisposedException` (disposed envelope or `PooledBufferWriter`) and exceptions from a foreign `IBufferWriter<byte>` propagate.

**What it writes:**

| Envelope | Output |
| --- | --- |
| Payload failure without per-item framing: ingest failures, syntax errors, `TrailingContent`, `InvalidRoot`, `EmptyBatch`, `BatchTooLarge` | One error object, `id: null` (§7.1), HTTP from the payload table |
| `InvalidItem`, `MixedBatch` or `DuplicateId` on a batch | An array, one entry per item in request order, HTTP 200. A failed item gets its own error with its exposed id or `null`. Under `DuplicateId`, a valid item flagged `DuplicateIdInBatch` gets -32600 with the `DuplicateId` message (default `Invalid Request`) and its id. Any other valid request gets -32600 `Batch rejected`. A valid notification gets nothing. |
| `Success` with every message failed | Each message's own error: one object for a single message, an array for a batch, HTTP 200 |
| `Success` with at least one valid message | Nothing (`rejected = false`), even when other items failed |

**After `rejected = false`**, apply the [consumer contract summary](proxy-guide.md#consumer-contract-summary) before forwarding anything. The example below applies rules 1 to 3, 6 and 7: an exact allowlist on `Success` messages, `InspectionIncomplete` with `OpaqueParams` tolerated for allowlisted methods only, and `RawForwardingUnsafe`. It rejects everything else. `dialect` is the `Dialect` of the parser options you parsed with (for example `RpcOptions.Request.Dialect`).

```csharp
// Exact, case-sensitive names whose params you forward uninspected. Every 0.1.0 method is Unlisted, so this list is
// the explicit allowance rule 6 requires.
private static readonly byte[][] Allowed = ["eth_chainId"u8.ToArray(), "eth_blockNumber"u8.ToArray()];

// Rule 7: every 0.1.0 message carries OpaqueParams. Tolerate it for allowlisted methods; deny the rest of the set.
private static readonly RpcMessageFlags Incomplete = RpcFlagSets.InspectionIncomplete & ~RpcMessageFlags.OpaqueParams;

/// <summary>The HTTP status to answer with; 0 to forward the body raw; -1 to reject or re-frame.</summary>
public static int Handle(RpcParser parser, RpcDialect dialect, ReadOnlySpan<byte> body, ArrayBufferWriter<byte> response)
{
    RpcParseContext context = new(RpcProtocol.Evm, RpcTransportKind.Http);
    RpcParseStatus status = parser.TryParseRequest(body, in context, out RpcEnvelope envelope, out _);
    using (envelope)
    {
        RpcWriteStatus written = RpcErrorWriter.TryWriteRejection(
            envelope, status, RpcErrorMapping.Default, response, out bool rejected, out int httpStatus);
        if (written != RpcWriteStatus.Success)
        {
            response.Clear(); // fail closed: rejected is true, forward nothing
            return written == RpcWriteStatus.ResourceExhausted ? 503 : 500;
        }

        if (rejected)
        {
            return httpStatus; // send response.WrittenSpan as the body
        }

        RpcMessageFlags denied = Incomplete | RpcFlagSets.RawForwardingUnsafe(dialect);
        for (int i = 0; i < envelope.Count; i++)
        {
            RpcMessage message = envelope[i];
            if (status != RpcParseStatus.Success || message.Status != RpcMessageStatus.Success
                || (message.Flags & denied) != 0 || !IsAllowed(envelope.GetMethodName(i)))
            {
                return -1; // answer with your own errors; a failed message exposes only its id
            }
        }

        return 0; // every message succeeded, is allowed and is raw-safe (rules 1 to 3, 6, 7)
    }
}

private static bool IsAllowed(ReadOnlySpan<byte> method)
{
    foreach (byte[] name in Allowed)
    {
        if (method.SequenceEqual(name))
        {
            return true;
        }
    }

    return false;
}
```

Results with `RpcOptions.Default` and `RpcDialect.Unknown`:

| Body | Result |
| --- | --- |
| `{"jsonrpc":"2.0","id":1,"method":"admin_addPeer","params":["x"]}` | -1: not allowlisted, so nothing is forwarded |
| `{"jsonrpc":"2.0","id":2,"method":"eth_blockNumber","method":"admin_addPeer","params":["x"]}` | 200 with `{"jsonrpc":"2.0","id":2,"error":{"code":-32600,"message":"Invalid Request"}}`: the duplicate `method` fails the message |
| `{"jsonrpc":"2.0","id":3,"method":"eth_blockNumber","params":[]}` | 0: forward the body raw |

### Golden output for each §6.7 row

Payloads and bytes come from `test/EccentricWare.Web3.RPC.Tests/Writing/RejectionGoldenTests.cs`, which parses each payload through every entry point and asserts these bytes. `E(id, code, message)` stands for `{"jsonrpc":"2.0","id":<id>,"error":{"code":<code>,"message":"<message>"}}`. The writer emits no whitespace.

| §6.7 row | Profile | Payload | Envelope | `rejected`, HTTP | Body |
| --- | --- | --- | --- | --- | --- |
| Empty batch | Strict | `[]` | `EmptyBatch` | true, 200 | `{"jsonrpc":"2.0","id":null,"error":{"code":-32600,"message":"Invalid Request"}}` |
| Invalid JSON | Strict | `{"jsonrpc":"2.0","id":1,"method":"m",}` | `InvalidJson` | true, 400 | `{"jsonrpc":"2.0","id":null,"error":{"code":-32700,"message":"Parse error"}}` |
| Non-objects | Compatible | `[1, "a"]` | `Success` | true, 200 | `[E(null,-32600,Invalid Request),E(null,-32600,Invalid Request)]` (Strict: same bytes via `InvalidItem`) |
| One-item batch | Strict | `[{"jsonrpc":"2.0","id":7}]` | `InvalidItem` | true, 200 | `[{"jsonrpc":"2.0","id":7,"error":{"code":-32600,"message":"Invalid Request"}}]` |
| One valid item | Strict | `[{"jsonrpc":"2.0","id":7,"method":"m"}]` | `Success` | false, 0 | none |
| Only notifications | Strict | `[{"jsonrpc":"2.0","method":"a"},{"jsonrpc":"2.0","method":"b"}]` | `Success` | false, 0 | none; `RpcBatchWriter.TryComplete` reports `hasBody = false` |
| Over `MaxBatchItems` (2) | Strict | three valid requests | `BatchTooLarge` | true, 200 | `{"jsonrpc":"2.0","id":null,"error":{"code":-32005,"message":"Limit exceeded"}}` |
| Duplicate ids | Strict | `[{…"id":"a"…},{…"id":"\u0061"…},{…"id":2…},{notification}]` | `DuplicateId` | true, 200 | `[E("a",-32600,Invalid Request),E("\u0061",-32600,Invalid Request),E(2,-32600,Batch rejected)]` |
| Mixed batch | Compatible | request 1, response 2, notification, `1`, error response 3 | `MixedBatch` | true, 200 | `[E(1,-32600,Batch rejected),E(2,-32600,Invalid Request),E(null,-32600,Invalid Request),E(3,-32600,Invalid Request)]` |

**Strict batch with invalid items** (`InvalidItem`, HTTP 200). Line breaks added:

```text
Payload                                                      -> Entry
{"jsonrpc":"2.0","id":1,"method":"eth_blockNumber"}          -> {"jsonrpc":"2.0","id":1,"error":{"code":-32600,"message":"Batch rejected"}}
{"jsonrpc":"2.0","method":"eth_subscription","params":["0x1"]} -> (none: valid notification)
{"jsonrpc":"2.0","id":"a","method":""}                       -> {"jsonrpc":"2.0","id":"a","error":{"code":-32600,"message":"Invalid Request"}}
2                                                            -> {"jsonrpc":"2.0","id":null,"error":{"code":-32600,"message":"Invalid Request"}}
{"jsonrpc":"2.0"}                                            -> {"jsonrpc":"2.0","id":null,"error":{"code":-32600,"message":"Invalid Request"}}
{"jsonrpc":"2.0","id":3,"method":"m","params":"x"}           -> {"jsonrpc":"2.0","id":3,"error":{"code":-32602,"message":"Invalid params"}}
{"jsonrpc":"2.0","id":4,"method":"\uD800"}                   -> {"jsonrpc":"2.0","id":4,"error":{"code":-32602,"message":"Invalid params"}}
{"jsonrpc":"2.0","id":5,"method":"m","params":[{"\uD800":1}]} -> {"jsonrpc":"2.0","id":5,"error":{"code":-32600,"message":"Invalid Request"}}
null                                                         -> {"jsonrpc":"2.0","id":null,"error":{"code":-32600,"message":"Invalid Request"}}
```

Items 7 and 8 show both `InvalidEscape` contexts. The same batch in `Compatible` keeps its valid items, so `TryWriteRejection` writes nothing.

## Direct use of `RpcErrorWriter` and `RpcBatchWriter`

Use these to write your own errors, for example a policy denial. Both are mutable `ref struct`s over an `IBufferWriter<byte>`.

| Topic | `RpcErrorWriter` | `RpcBatchWriter` |
| --- | --- | --- |
| Shape | One error object, no brackets | `isBatch: true`: `[` before the first entry, `,` between, `]` on `TryComplete`. `isBatch: false`: at most one object |
| Calls | One `TryWriteError` | `TryWriteError` per entry in request order, then `TryComplete(out bool hasBody)` |
| No entries | n/a | `hasBody = false`, nothing written: send no body (§6.7) |
| Filtering | n/a | None: you leave out valid notifications yourself |
| Faulted state | Any second call, and any call on `default`, returns `InvalidState` | After any failure (an exception from the output included), after `TryComplete`, on `default`, or on a second entry in single mode: every call returns `InvalidState` |
| Failed call | Writes nothing | Writes nothing, but earlier entries stay: discard the output |

**Id token** (§7.3). The writers echo the raw token byte for byte. Valid tokens: empty (written as `null`), `null`, an RFC 8259 number, or an RFC 8259 string of valid UTF-8. Anything else returns `InvalidArgument` and writes nothing.

| Accepted | Refused |
| --- | --- |
| `0`, `-12`, `1.5`, `1e10`, `1E10`, `1e+2`, `18446744073709551616` | `01`, `+1`, `1.`, `.5`, `1e`, `0x1`, `NaN`, `Infinity` |
| `""`, `"a"`, `"\u00e9\uABCD"`, `"\uD800"` (lone surrogate escape), `"é"` | `"abc`, `"\x"`, `"\u12"`, `'a'`, `true`, `{}`, `[1]`, `Null` |
| `null` | ` 1`, `1 `, or a leading tab (no surrounding whitespace) |

Pass `envelope.GetIdToken(i)` for a parsed message. It is empty when the parser did not expose the id.

**Escaping.** The writers escape the message: `"` and `\` get a backslash, bytes below 0x20 become `\u00XX`, and every other byte, multi-byte UTF-8 included, is copied. A message that is not valid UTF-8 returns `InvalidArgument`.

**Budget refusal.** On a `PooledBufferWriter`, a refused rent returns `ResourceExhausted` and faults the writer. In batch mode each entry reserves one extra byte, so `TryComplete` never needs a new rent on a pooled output. A foreign `IBufferWriter<byte>` is called through `GetSpan`: its exceptions propagate, a short span returns `ResourceExhausted`, and it may refuse the closing `]`.

**Pass by `ref`.** A copy of either writer keeps its own state. Two copies of an `RpcErrorWriter` both return `Success` and put two objects in the output; two copies of an `RpcBatchWriter` frame the array twice. Pass the writer to helpers as `ref`:

```csharp
// Policy denial of a payload whose messages all succeeded: every request gets -32601, notifications get nothing.
public static RpcWriteStatus DenyAll(RpcEnvelope envelope, IBufferWriter<byte> output, out bool hasBody)
{
    hasBody = false;
    RpcBatchWriter writer = new(output, envelope.IsBatch);
    for (int i = 0; i < envelope.Count; i++)
    {
        RpcWriteStatus status = Deny(ref writer, envelope, i);
        if (status != RpcWriteStatus.Success)
        {
            return status; // the writer is faulted: discard output
        }
    }

    return writer.TryComplete(out hasBody);
}

private static RpcWriteStatus Deny(ref RpcBatchWriter writer, RpcEnvelope envelope, int index)
{
    if (envelope[index].Kind == RpcMessageKind.Notification)
    {
        return RpcWriteStatus.Success; // a valid notification never gets a reply
    }

    return writer.TryWriteError(envelope.GetIdToken(index), (int)RpcErrorCode.MethodNotFound, "Method not found"u8);
}
```

## `RpcErrorCode`

`int`-backed (§11.8). Only the JSON-RPC 2.0 codes and `ExecutionReverted` carry a portable meaning across nodes. The library reserves no codes for consumer denials.

| Value | Name | Source |
| --- | --- | --- |
| -32700 | `ParseError` | JSON-RPC 2.0 |
| -32600 | `InvalidRequest` | JSON-RPC 2.0 |
| -32601 | `MethodNotFound` | JSON-RPC 2.0 |
| -32602 | `InvalidParams` | JSON-RPC 2.0 |
| -32603 | `InternalError` | JSON-RPC 2.0 |
| -32000 | `InvalidInput` | EIP-1474; geth's generic server error |
| -32001 | `ResourceNotFound` | EIP-1474 |
| -32002 | `ResourceUnavailable` | EIP-1474; geth timeouts |
| -32003 | `TransactionRejected` | EIP-1474; geth oversized responses |
| -32004 | `MethodNotSupported` | EIP-1474 |
| -32005 | `LimitExceeded` | EIP-1474 |
| -32006 | `JsonRpcVersionNotSupported` | EIP-1474 |
| 3 | `ExecutionReverted` | geth; `data` holds the revert bytes in hex |
| 4 | `SyncTimeout` | geth `eth_sendRawTransactionSync`; `data` holds the transaction hash |

§11.8 also lists codes 5 and 6 (EIP-7966) and -38000 to -38099 (`eth_simulateV1`). The enum has no members for them; use the integer values.

## Where the spec and the code differ

The code follows the "Today" text of the specification (Draft 0.8). Changes the specification still marks Pending for `RpcErrorMapping` (§7.4) are not in 0.1.0, and the tables above show the code. Two points are easy to misread:

- `RpcBatchWriter` with no entries reports `hasBody = false` and writes nothing. The one error object for an empty batch comes from `TryWriteRejection` (§11.5).
- `RpcErrorCode` has no members for codes 5 and 6 or -38000 to -38099 (§11.8). Use the integer values.

The batch merger (`RpcBatchMerger`, §11.5) is from P5; until then `RpcBatchWriter` is the only framing helper.
