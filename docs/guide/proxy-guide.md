# Building a JSON-RPC proxy or firewall

This guide shows you how to put EccentricWare.Web3.RPC 0.1.0 in front of an EVM node such as geth, as a firewall that
rejects what it cannot vouch for. It follows the consumer contract in the package README
([spec §15.3](../design-spec.md#153-flag-sets-and-consumer-contract)), whose rule numbers it cites. Section marks (§) in this guide refer to
the [design specification](../design-spec.md).

0.1.0 gives you a fail-closed request parser, flags on every message and error writers. It has no method registry
(every method is `Unlisted`), forward builder, canonicaliser, batch merger, interceptors, response parser or transports;
P2 to P7 add them (section 6). Until then your code makes every forwarding decision.

## Consumer contract summary

The rules live in the [package README](../../src/EccentricWare.Web3.RPC/README.md#consumer-contract), which wins on any
difference. Other guides link here.

| Rule | In short |
| --- | --- |
| 1 | Forward only `Success` messages from `Success` payloads. A failed message gives you only its id, for the error reply; never forward its bytes. |
| 2 | Forward the body raw only when `AllMessagesSucceeded` is true (synchronous overloads: payload and every message status `Success`) and no message has a `RawForwardingUnsafe(dialect)` flag. |
| 3 | Reject every message with a `RawForwardingUnsafe` flag. |
| 4 | Drop failed items by re-framing from the `Range` slices of `Success` messages and answering the others yourself, or reject the payload. Re-framing never makes a flagged message safe. |
| 5 | `rejected == false` from `TryWriteRejection` means a valid message survives, not that the body is safe raw: apply rules 2 to 4. |
| 6 | Reject `Unlisted` methods unless you allow them explicitly. Every 0.1.0 method is `Unlisted`. |
| 7 | Reject, or handle specially, `InspectionIncomplete` flags. Every 0.1.0 message carries `OpaqueParams`. |
| 8 | Compare flags and enum values for equality; never rely on enum order. |
| 9 | Keep a borrowed payload unmodified until the envelope is disposed. |
| 10 | Dispose envelopes from ordinary code, never from a finaliser or from work a finaliser starts. |

One enum is ordered by design: `RpcEventLevel` values match `LogLevel` (`src/EccentricWare.Web3.RPC/Diagnostics/RpcEventLevel.cs:3`),
so a sink may compare levels with `>=`.

## 1. Overview

The library parses the body and reports facts. Your policy turns them into a local error reply or a forwarded body built
from bytes the parser inspected. 0.1.0 does not parse the node's response, so the proxy streams it back unchanged.

```mermaid
sequenceDiagram
  autonumber
  participant C as Client
  participant H as Host (Kestrel endpoint)
  participant P as RpcParser
  participant F as Your policy
  participant N as Node (geth)
  C->>H: POST JSON-RPC body
  H->>P: ParseRequestAsync(Body, ContentLength)
  P-->>H: RpcParseResult (status, envelope)
  H->>F: Decide(result)
  F->>F: TryWriteRejection, then contract checks per message
  alt rejected by the parser or the policy
    F-->>H: error body and HTTP status
    Note over H: dispose the envelope
    H-->>C: JSON-RPC error response
  else allowed
    F-->>H: upstream body from the Range slices of Success messages
    Note over H: dispose the envelope
    H->>N: POST body (raw, or re-framed without failed items)
    N-->>H: response
    H-->>C: response streamed through, unparsed in 0.1.0
  end
```

## 2. Minimal working example

The endpoint lives in **your** project, an ASP.NET Core app (`Microsoft.NET.Sdk.Web`) that references the
`EccentricWare.Web3.RPC` package. The library has no ASP.NET Core dependency; it reads any `Stream`.

```csharp
// Program.cs in your proxy project (Microsoft.NET.Sdk.Web). The library itself does not depend on ASP.NET Core.
using System.Buffers;
using System.Net;
using System.Net.Http.Headers;
using System.Text;
using EccentricWare.Web3.RPC;
using EccentricWare.Web3.RPC.Buffers;
using EccentricWare.Web3.RPC.Methods;
using EccentricWare.Web3.RPC.Parsing;
using EccentricWare.Web3.RPC.Writing;

WebApplication app = WebApplication.CreateBuilder(args).Build();
Uri nodeUrl = new(app.Configuration["NodeUrl"] ?? "http://127.0.0.1:8545/");
const long MaxResponseBytes = 16L << 20; // 0.1.0 does not parse node responses, so cap their size here

// Build once and share: options and parser are immutable and thread-safe. Section 4 has fuller settings.
if (!new RpcOptions.Builder()
        .UseRequest(RpcParserOptions.Default with { Profile = RpcProfile.Strict, Dialect = RpcDialect.Geth })
        .UsePool(new RpcBufferPool(maxOutstandingBytes: 256L << 20))
        .TryBuild(out RpcOptions? options, out IReadOnlyList<string> errors))
    throw new InvalidOperationException(string.Join(Environment.NewLine, errors));

RpcParser parser = new(options, new RpcMethodRegistryBuilder().Build());
using HttpClient node =
    new(new SocketsHttpHandler { AllowAutoRedirect = false, AutomaticDecompression = DecompressionMethods.None });

app.MapPost("/", async (HttpContext http) =>
{
    if (http.Request.Headers.ContentEncoding.Count != 0)
    {
        http.Response.StatusCode = StatusCodes.Status415UnsupportedMediaType; // see the checklist
        return;
    }
    RpcParseResult result = await parser.ParseRequestAsync(http.Request.Body, http.Request.ContentLength,
        new RpcParseContext(RpcProtocol.Evm, RpcTransportKind.Http), http.RequestAborted);
    ArrayBufferWriter<byte> reply = new(), upstream = new();
    int status;
    using (RpcEnvelope envelope = result.Envelope) // disposing a default envelope does nothing
        status = Firewall.Decide(result, options.Request.Dialect, reply, upstream);
    if (status != 0) // answer locally and forward nothing
    {
        http.Response.StatusCode = status;
        if (reply.WrittenCount != 0)
        {
            http.Response.ContentType = "application/json";
            await http.Response.Body.WriteAsync(reply.WrittenMemory, http.RequestAborted);
        }
        if (result.Status == RpcParseStatus.PayloadTimeout) // the body was left unread: close the connection (section 5)
        {
            await http.Response.CompleteAsync();
            http.Abort();
        }
        return;
    }
    using CancellationTokenSource deadline = CancellationTokenSource.CreateLinkedTokenSource(http.RequestAborted);
    deadline.CancelAfter(TimeSpan.FromSeconds(30)); // covers the send and the response copy
    using HttpRequestMessage request = new(HttpMethod.Post, nodeUrl);
    request.Content = new ReadOnlyMemoryContent(upstream.WrittenMemory);
    request.Content.Headers.ContentType = new MediaTypeHeaderValue("application/json");
    try
    {
        using HttpResponseMessage response =
            await node.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, deadline.Token);
        if (response.Content.Headers.ContentLength > MaxResponseBytes)
        {
            http.Response.StatusCode = StatusCodes.Status502BadGateway;
            return;
        }
        http.Response.StatusCode = (int)response.StatusCode;
        http.Response.ContentType = response.Content.Headers.ContentType?.ToString();
        await using Stream body = await response.Content.ReadAsStreamAsync(deadline.Token);
        if (!await Relay.TryCopyAsync(body, http.Response.Body, MaxResponseBytes, deadline.Token)) // unparsed in 0.1.0
            http.Abort(); // over the cap: drop the connection rather than end a cut-off body cleanly
    }
    catch (Exception ex) when ((ex is HttpRequestException or IOException or OperationCanceledException) && !http.Response.HasStarted)
    {
        http.Response.StatusCode = StatusCodes.Status502BadGateway;
    }
});

app.Run();

static class Relay
{
    // Copies source to target; returns false, with the copy stopped, once more than `limit` bytes arrive.
    public static async Task<bool> TryCopyAsync(Stream source, Stream target, long limit, CancellationToken token)
    {
        byte[] buffer = ArrayPool<byte>.Shared.Rent(16 * 1024);
        try
        {
            long copied = 0;
            for (int read; (read = await source.ReadAsync(buffer, token)) != 0;)
            {
                if ((copied += read) > limit) return false;
                await target.WriteAsync(buffer.AsMemory(0, read), token);
            }
            return true;
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(buffer);
        }
    }
}

static class Firewall
{
    // Exact, case-sensitive names whose params you accept uninspected: 0.1.0 inspects no params.
    private static readonly byte[][] Allowed =
        [.. new[] { "eth_chainId", "eth_blockNumber", "eth_getBalance", "net_version" }.Select(Encoding.UTF8.GetBytes)];

    // 0.1.0 sets OpaqueParams on every message: tolerate it for allowlisted methods, and nothing else in the set.
    private static readonly RpcMessageFlags Denied =
        (RpcFlagSets.InspectionIncomplete & ~RpcMessageFlags.OpaqueParams) | RpcFlagSets.Suspicious;

    // Returns the HTTP status of a local reply, or 0 when `upstream` holds the body to forward.
    public static int Decide(
        in RpcParseResult result, RpcDialect dialect, ArrayBufferWriter<byte> reply, ArrayBufferWriter<byte> upstream)
    {
        RpcEnvelope envelope = result.Envelope;
        RpcWriteStatus written = RpcErrorWriter.TryWriteRejection(
            envelope, result.Status, RpcErrorMapping.Default, reply, out bool rejected, out int httpStatus);
        if (written != RpcWriteStatus.Success) return Fail(reply);
        if (rejected) return httpStatus; // the parse rejected everything; reply holds the response
        // rejected == false only means that one valid message survives: check every message.
        RpcMessageFlags deny = Denied | RpcFlagSets.RawForwardingUnsafe(dialect);
        bool forward = result.AllMessagesSucceeded;
        for (int i = 0; forward && i < envelope.Count; i++) forward = DenyCode(envelope, i, deny) == 0;
        if (forward)
        {
            // Rule 2 holds and every message passed rules 3, 6 and 7: forward the bytes exactly as received.
            upstream.Write(envelope.GetPayload());
            return 0;
        }

        // No batch merger before P5, so a denial rejects the whole payload, framed as the request was.
        RpcBatchWriter batch = new(reply, envelope.IsBatch);
        for (int i = 0; i < envelope.Count && written == RpcWriteStatus.Success; i++)
        {
            RpcMessage message = envelope[i];
            ReadOnlySpan<byte> id = envelope.GetIdToken(i);
            if (message.Status != RpcMessageStatus.Success) // the parser's own error, as TryWriteRejection writes it
                written = batch.TryWriteError(id, RpcErrorMapping.GetCode(envelope, i), RpcErrorMapping.Default.GetMessageUtf8(envelope, i));
            else if (message.Kind == RpcMessageKind.Notification)
                continue; // a valid notification gets no reply
            else
            {
                int code = DenyCode(envelope, i, deny);
                written = code == 0
                    ? batch.TryWriteError(id, (int)RpcErrorCode.InvalidRequest, RpcErrorMapping.BatchRejectedMessageUtf8)
                    : batch.TryWriteError(id, code, "request not allowed"u8);
            }
        }

        if (written != RpcWriteStatus.Success || batch.TryComplete(out bool hasBody) != RpcWriteStatus.Success)
            return Fail(reply);
        return hasBody ? StatusCodes.Status200OK : StatusCodes.Status204NoContent;
    }

    // 0 allows message i; anything else is the error code to answer a valid message with.
    public static int DenyCode(RpcEnvelope envelope, int i, RpcMessageFlags deny)
    {
        RpcMessage message = envelope[i];
        if (message.Status != RpcMessageStatus.Success || (message.Flags & deny) != 0)
            return (int)RpcErrorCode.InvalidRequest;

        ReadOnlySpan<byte> method = envelope.GetMethodName(i);
        foreach (byte[] name in Allowed)
            if (method.SequenceEqual(name)) return 0;
        return (int)RpcErrorCode.MethodNotFound; // Unlisted, and not allowed explicitly
    }

    private static int Fail(ArrayBufferWriter<byte> reply)
    {
        reply.Clear();
        return StatusCodes.Status500InternalServerError;
    }
}
```

`Decide` runs synchronously inside the `using` statement, so spans never cross an `await`, and the envelope returns to
the pool before the node call starts. `TryWriteRejection` answers every payload the parser rejected, ingest failures
with a `default` envelope included; `rejected == false` only means one valid message survives (rule 5).

`GetPayload()` returns the received bytes, valid until the envelope is disposed; `Decide` copies them into `upstream`
before then. Its XML documentation states the precondition the example checks: `AllMessagesSucceeded`, and rules 3, 6
and 7 for every message. When `Decide` answers per item, `RpcErrorMapping.GetCode(envelope, i)` and
`GetMessageUtf8(envelope, i)` give a failed message the code and message `TryWriteRejection` would write, including
-32600 or -32602 for the two `InvalidEscape` contexts (§7.4).

Checked against the source at version 0.1.0: the example above, the re-framing helper in section 3
and the options example in section 4 compile with warnings as errors. The table records a run in front of a stub node
that echoes the body it receives, or sends 17 MiB for the last two rows. At 0.1.0 the rows that the proxy answers
itself (the decoy, the malformed body, the rejected batch, the stalled body and the gzip body) were run again with the
same results; the rows that need a node were not repeated.

| Request | Proxy answer | Reached the node |
| --- | --- | --- |
| `eth_blockNumber`, valid | The node's response, HTTP 200 | Yes, unchanged |
| Decoy: `"method":"eth_blockNumber","method":"admin_addPeer"` | -32600 with `id` 2, HTTP 200 | No |
| Malformed JSON | -32700 with `id: null`, HTTP 400 | No |
| Batch: allowed request and allowed notification | The node's response | Yes, unchanged |
| Batch: allowed request, `admin_peers`, notification | `[-32600 Batch rejected, -32601]`; the notification gets nothing | No |
| Body that sends 10 bytes and stalls | -32005, HTTP 408, after about 2 s, then a connection reset | No |
| `Content-Encoding: gzip` | HTTP 415 | No |
| Node response of 17 MiB with `Content-Length` | HTTP 502, no body | Yes |
| Node response of 17 MiB without `Content-Length` | 16,777,216 bytes, then a connection reset | Yes |

With the same example under `Compatible`, a batch of an allowed request, an `InvalidEscape` in a params member name and
one in the method value got `[-32600 Batch rejected, -32600 Invalid Request, -32602 Invalid params]`, and nothing reached
the node.

After a `PayloadTimeout` the parser leaves the rest of the body unread, so Kestrel cannot drain it. Without the
`CompleteAsync` and `Abort` lines, Kestrel logs error 67 ("automatic draining of the request body failed because the
body reader is in an invalid state") and closes the connection itself. With them, the client gets the 408 reply, then a
connection reset, and nothing is logged. Section 5 gives the alternative.

## 3. Policy recipes

### Method allowlist

- Match `envelope.GetMethodName(i)` on `Success` messages only. A failed message exposes an empty name, and its `Range`
  may hold a decoy method that the node would run.
- Compare exact bytes. 0.1.0 has an empty registry, so it cannot flag fold variants such as `ETH_blockNumber`
  (`MethodFoldVariant` arrives with the registry in P2). An exact comparison rejects them anyway.
- The allowlist is the explicit allowance rule 6 requires for `Unlisted` methods. `MethodFlags`, `Intent`, `Cost` and
  `RiskLevel` hold the constant values for an unmatched method in 0.1.0, so they tell you nothing yet.
- List only methods whose params you accept uninspected: 0.1.0 cannot check those of `eth_call`,
  `eth_sendRawTransaction` or `debug_*` (EVM facts arrive in P3).

### Inspection and suspicion flags

- Every message in 0.1.0 carries `OpaqueParams`, which belongs to `RpcFlagSets.InspectionIncomplete`. Rule 7 says reject
  or handle specially. The example's special handling: tolerate `OpaqueParams` for allowlisted methods, and deny every
  other flag in the set, such as `OpaqueFoldDuplicate` or `ParamsNotExtracted`.
- Deny `RpcFlagSets.Suspicious`. `Strict` fails most of these constructs outright; `Compatible` turns some into flags,
  such as `MethodEscaped` and `DuplicateIdInBatch`. Test flags with masks and statuses for equality (rule 8).

### Raw forwarding or re-framing

Rules 2 to 4 decide between the two; canonical forwarding replaces re-framing in P5. Pass the `Dialect` of the
options you parsed with.

- **Raw:** `envelope.GetPayload()` returns the body exactly as received, on every entry point; for a borrowed parse it is
  your own memory (rule 9). Forward it only when `AllMessagesSucceeded` is true and every message passes rules 3, 6 and
  7, as the example does. A payload with a failed message never goes upstream raw, because the node would run the failed
  message too. The bytes include any byte-order mark: `Strict` rejects one (`BomNotAllowed`), but `Compatible` and
  `Permissive` skip it while parsing, so a raw body forwarded under those profiles still starts with it. A node that
  refuses a byte-order mark, such as geth, rejects that body, which fails closed; re-frame if you need it removed.
- **Re-framed:** to drop failed or denied items instead, rebuild the body from the `Range` of each `Success` message
  that your policy allows. Only whitespace outside the messages changes, and a byte-order mark is dropped. Pass the
  same policy the example applies, for example
  `(env, i) => Firewall.DenyCode(env, i, deny) == 0`: a message the policy denies
  (`Unlisted` and not allowlisted, `RawForwardingUnsafe`, `Suspicious`, or `InspectionIncomplete` other than
  `OpaqueParams`) must never be copied.

```csharp
using System.Buffers;
using EccentricWare.Web3.RPC;
using EccentricWare.Web3.RPC.Writing;

static class Reframe
{
    // Copies the raw bytes of the Success messages that `allowed` accepts, framed as the request was. False when none
    // survives or a copy fails. `allowed` is your forwarding policy (rules 3, 6 and 7); it sees only Success messages.
    public static bool TryWriteAllowedMessages(
        RpcEnvelope envelope, Func<RpcEnvelope, int, bool> allowed, IBufferWriter<byte> body)
    {
        int copied = 0;
        body.Write(envelope.IsBatch ? "["u8 : default);
        for (int i = 0; i < envelope.Count; i++)
        {
            RpcMessage message = envelope[i];
            if (message.Status != RpcMessageStatus.Success || !allowed(envelope, i)) continue;
            body.Write(copied++ == 0 ? default : ","u8);
            if (envelope.CopyTo(message.Range, body) != RpcWriteStatus.Success) return false;
        }
        body.Write(envelope.IsBatch ? "]"u8 : default);
        return copied != 0;
    }
}
```

Re-framing never makes a flagged message safe, and it leaves the dropped items unanswered: 0.1.0 cannot splice your
errors into the node's response, so the example rejects the whole payload instead.

### Batches and notifications

- Under `Strict`, a batch with a failed item gives `InvalidItem`, duplicate ids give `DuplicateId`, and
  `TryWriteRejection` answers each item. The example still checks `AllMessagesSucceeded`, so other profiles stay safe.
- A notification is a `Success` message with `Kind == RpcMessageKind.Notification`. It gets no reply entry; a reply with
  no entries has no body, and the example answers HTTP 204. Apply the full policy anyway: the node runs notifications.
- `MaxBatchItems` caps batch size (-32005 above it), and `[]` gives -32600.

### Ids

- 0.1.0 forwards client ids unchanged; id rewriting (`ForwardIdMode.Rewrite`) comes with the forward builder in P5.
  Each HTTP upstream request is its own exchange, so ids from different clients cannot collide. Do not multiplex
  clients onto one upstream WebSocket before P7.
- Echo ids with `envelope.GetIdToken(i)`, the raw token; the writers turn an empty token (an id the parser did not
  expose) into `null`. `Strict` rejects `null` and non-integral ids, and `MaxIdBytes` (128) caps their length.

## 4. Configuration for a firewall

```csharp
using EccentricWare.Web3.RPC;
using EccentricWare.Web3.RPC.Buffers;
using EccentricWare.Web3.RPC.Diagnostics;
using EccentricWare.Web3.RPC.Ingest;
using EccentricWare.Web3.RPC.Parsing;

static class FirewallOptions
{
    public static RpcOptions Build(IRpcEventSink audit)
    {
        RpcParserOptions request = RpcParserOptions.Default with
        {
            Profile = RpcProfile.Strict,   // a batch with any failed item is rejected whole
            Dialect = RpcDialect.Geth,     // the node raw bytes go to
            Limits = RpcParserLimits.Default with { MaxPayloadBytes = 1 << 20, MaxBatchItems = 20 },
        };
        RpcIngestOptions ingest = RpcIngestOptions.Default with // slow-body defence
        {
            MaxReadDuration = TimeSpan.FromSeconds(10), MinDataRateBytesPerSecond = 4 * 1024,
            DataRateGracePeriod = TimeSpan.FromSeconds(2),
        };
        if (!new RpcOptions.Builder()
                .UseRequest(request)
                .UseIngest(ingest)
                .UsePool(new RpcBufferPool(maxOutstandingBytes: 256L << 20))
                .UseEvents(new RpcEventHub.Builder()
                    .SetLevel(RpcEventId.UnlistedMethod, RpcEventLevel.Debug) // fires for every message in 0.1.0
                    .AddSink(audit))
                .TryBuild(out RpcOptions? options, out IReadOnlyList<string> errors))
            throw new InvalidOperationException(string.Join(Environment.NewLine, errors));
        return options;
    }
}

sealed partial class AuditSink(ILogger<AuditSink> logger) : IRpcEventSink
{
    // RpcEventLevel values match LogLevel by design, so an ordered comparison is safe (see the contract summary).
    public bool IsEnabled(RpcEventLevel level, RpcEventCategory category) => level >= RpcEventLevel.Information;

    // Runs synchronously on the request path: keep it fast, non-blocking and non-throwing.
    public void OnEvent(in RpcEvent e)
    {
        Span<char> text = stackalloc char[512];
        string line = new(text[..e.FormatMessage(text)]);
        LogLevel level = e.Level == RpcEventLevel.Information ? LogLevel.Information
            : e.Level == RpcEventLevel.Warning ? LogLevel.Warning : LogLevel.Error;
        Log(logger, level, line);
    }

    [LoggerMessage(Message = "{RpcEvent}")]
    private static partial void Log(ILogger logger, LogLevel level, string rpcEvent);
}
```

Build the options after `app` exists, with
`FirewallOptions.Build(new AuditSink(app.Services.GetRequiredService<ILogger<AuditSink>>()))`.

| Setting | Why |
| --- | --- |
| `Profile = RpcProfile.Strict` | The default; set it anyway. It rejects a BOM, a missing `jsonrpc`, unknown envelope members, escaped or non-ASCII methods, object params, `null` ids, and any batch with a failed item. |
| `Dialect = RpcDialect.Geth` | Only for the geth release it was verified against (`RpcDialectInfo.For(dialect).VerifiedAgainst`, geth v1.17.10 in 0.1.0). It accepts the key bytes `ſ` and `K`, and removes `KeyFoldVariant` from `RawForwardingUnsafe`, because Go folds keys as the library does (§6.6). Use `Unknown` for older geth and every other node. |
| `Limits` | Size them for your traffic. The defaults allow 4 MiB payloads and 100-item batches. `TryBuild` checks that `Response.Limits.MaxBatchItems` covers the request limit. |
| `RpcBufferPool(maxOutstandingBytes: …)` | Create one per process or listener and share it. Caps live pooled bytes across all requests. A rent refused during ingest gives payload `ResourceExhausted` (HTTP 503) with a `default` envelope. In the walk, a refused arena chunk or duplicate-key growth fails the message with `ArenaExhausted` (-32005), and a refused batch-id buffer gives payload `ResourceExhausted` (HTTP 503) with a `default` envelope. |
| `MaxReadDuration`, `MinDataRateBytesPerSecond`, `DataRateGracePeriod` | The slowloris defence: a body slower than the rate after the grace period, or longer than the duration, gives `PayloadTimeout` (HTTP 408). Do not set the rate to 0. |
| `UseEvents` | Parse events for audit logs (§13). The sink runs synchronously on the request path. |

On events: `UnlistedMethod` (2001) fires for every valid message in 0.1.0, so the example demotes it to `Debug`. The sink
keeps `MessageRejected` (1002, `Information`), the only event for a rejected single message such as the decoy, and the
`Warning` events `PayloadRejected`, `IngestTimeout`, `SuspiciousInput` and `ResourceExhausted`. Unlisted method names
stay out of events unless you call `IncludeUnlistedMethodNames(true)` (escaped, truncated to 64 bytes). The hub
rate-limits `Warning` and below to 100 events per second per id. Record your own denials with `options.Events.Emit`,
using an id from `RpcEventId.MinConsumerId` (60000) up and `RpcEventCategory.Consumer`; those share one rate bucket.
`Emit` returns `true` only when a sink received the event, so `false` also covers a rate-limited or unwanted event.

## 5. Security checklist

| Pitfall | Rule |
| --- | --- |
| Forwarding when only `IsPayloadSuccess` is true | A single failed message leaves the payload status at `Success`, in every profile. Forward raw only when `AllMessagesSucceeded` is true and no message carries a `RawForwardingUnsafe` flag (rules 1 and 2). |
| Using the `Range` of a failed message | Its bytes may hold a decoy `method`. Take only the id from a failed message, for the error reply; never forward or classify its bytes (rule 1). |
| A dialect mismatch | `RawForwardingUnsafe(RpcDialect.Geth)` assumes Go's key folding. Pass the dialect you parsed with, and set `Geth` only when geth receives the bytes (§6.6). |
| An unlimited budget | `RpcBufferPool.Shared` and `RpcOptions.Default` have no byte budget. Construct a pool with `maxOutstandingBytes`, so overload gives 503 replies instead of memory exhaustion (§15.2). |
| Forgetting `Dispose` | Dispose every valid envelope, failed ones included; a leaked envelope holds its pooled buffers and budget until the garbage collector finalises it. Dispose from ordinary code, never from a finaliser (rule 10). Spans taken from it are invalid afterwards, so copy what you need first (`CopyTo`). |
| Modifying borrowed buffers | After `TryParseRequestBorrowed`, keep the payload unmodified until you dispose the envelope, or the bytes you forward differ from the bytes the parser inspected (rule 9). |
| gzip bodies | The library never decompresses (§5.6). If you accept `Content-Encoding`, cap the decompressed size before parsing, and pass `null` as the declared length, because `Content-Length` counts compressed bytes. Otherwise refuse the body, as the example does. |
| Response bodies unparsed in 0.1.0 | The node's bytes reach the client unchecked: ids, sizes and error details. Point the proxy at a node you trust, keep the deadline, and cap the response size, as the example does with `MaxResponseBytes`. P5 adds response parsing and correlation; P6 adds upstream size caps and data-rate checks. |
| Error logs after a slow body | After `PayloadTimeout` the body is left unread, and Kestrel logs error 67 when it cannot drain it. Complete the response and abort the connection, as the example does. Or set Kestrel's `MinRequestBodyDataRate` so that it ends a stalled body before the parser's limits do (for example, a grace period shorter than `DataRateGracePeriod`); the status is then `PayloadAborted` (HTTP 400), not `PayloadTimeout`. Both were checked against Kestrel on .NET 10. |

## 6. Roadmap

The Version column is the specification's own phase numbering ([§21](../design-spec.md#21-implementation-phases)). The
first published release, 0.1.0, contains the P1 scope; the later phases are not yet built.

| Phase | Version | What it adds for proxies |
| --- | --- | --- |
| P2 | 0.2.0 | Method registry and classification: intent, cost, risk and method flags; fold-variant detection; `GetDescriptor`. Known methods stop being `Unlisted`; prefix-rule matches stay `Unlisted` with `OpaqueParams`. |
| P3 | 0.3.0 | EVM facts: param extraction, deep validation, grammar, raw transaction decoding, `ResourceIntensive` flags such as `CustomTracer`, and a differential harness against geth. |
| P4 | 0.4.0 | EIP-712 typed data: parsing, validation, digests and recognisers. |
| P5 | 0.5.0 | Response parser and correlation; dispositions (§11.3), with `Undecided` failing closed; `RpcForwardBuilder` with id rewriting; `RpcBatchMerger`; `RpcCanonicaliser`, which replaces re-framing; `RpcRedactor`; `RpcFilterMap` for tenant isolation (§11.9); request and response interceptors on the merger path (§12). |
| P6 | 0.6.0 | `HttpRpcTransport` with deadlines, size caps and no decompression (§14.2); transport middleware; transport events and metrics. |
| P7 | 0.7.0 | WebSocket client and server connections, subscriptions and the relay map, and notification interceptors (§12.4, §14.3). |

From P5, replace `Decide` with dispositions: mark each message `Forward`, `Reject`, `RespondLocally` or `Drop`, build
the upstream body with the forward builder, and let the merger answer every message in request order.
