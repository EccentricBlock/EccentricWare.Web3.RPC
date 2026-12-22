# EccentricWare.Web3.RPC

Allocation-free JSON-RPC 2.0 request codec for EVM nodes, with fail-closed parsing of untrusted input. It parses request payloads (single or batch) into a pooled, read-only envelope, flags everything a policy layer needs to know, and writes JSON-RPC error responses. Use it in front of a node (a firewall or proxy), or anywhere you must decide what to do with a JSON-RPC body you did not write.

The package is the codec side of a larger design. The interception pipeline and the HTTP and WebSocket transports are specified but not in the package yet; see [What the package does not do yet](#what-the-package-does-not-do-yet).

## Features

- **Request parser.** Single requests and batches, from a `ReadOnlySpan<byte>`, a `ReadOnlySequence<byte>`, borrowed memory or a `Stream`.
- **Fail closed.** The default `Strict` profile rejects invalid UTF-8, malformed or trailing JSON, duplicate or case-folded keys, a missing `jsonrpc`, `null` ids and any batch that holds a failed item. `Compatible` and `Permissive` accept more, and mark what they accepted with flags on each message.
- **Limits on every dimension.** Payload size, nesting depth, batch size, members per object, id and method length, and parameter count. A breach is a status, never an exception.
- **Slow-body defence.** Stream reads obey a maximum duration and a minimum data rate.
- **Allocation-free hot path.** Buffers and envelope state come from pools. The native AOT smoke test asserts 0 bytes allocated across span, batch and stream parses once warm.
- **Error writers.** `RpcErrorWriter` and `RpcBatchWriter` write the JSON-RPC error response and suggest an HTTP status for every parse failure.
- **Events.** An in-process hub with sinks, a fixed event catalogue and rate limiting, for audit logs and metrics.
- **Native AOT compatible.** The library sets `IsAotCompatible`, and CI publishes a native smoke app that uses it.
- **Node dialects.** `RpcDialect.Geth` is verified against geth v1.17.10 and tells the parser which key-folding rules the node applies.

## What the package does not do yet

Every method is `Unlisted`, because the method registry is empty, and every message carries `OpaqueParams`, because EVM params are not extracted. The package has no response parser, forward builder, canonicaliser, batch merger, interceptors or transports. It is an input-validation layer: your code decides what to forward and sends it. The [proxy guide](docs/guide/proxy-guide.md) shows a complete firewall built this way. The [architecture guide](docs/guide/architecture.md) and the [design specification](docs/design-spec.md) describe what is planned.

## Install

```bash
dotnet add package EccentricWare.Web3.RPC
```

Requires .NET 10. The package depends on `EccentricWare.Web3.DataTypes`, which currently declares a dependency on Entity Framework Core, so installing this package also restores EF Core and several `Microsoft.Extensions.*` packages that this library never uses. Check their versions against your application's. The [package README](src/EccentricWare.Web3.RPC/README.md#dependency-warning-ef-core-arrives-transitively) lists them.

## Quick start

Parse three payloads: a valid request, malformed JSON and a request without a method.

```csharp
using EccentricWare.Web3.RPC;
using EccentricWare.Web3.RPC.Methods;
using EccentricWare.Web3.RPC.Parsing;
using System.Text;

// Build once and share: the parser is immutable and thread-safe.
RpcParser parser = new(RpcOptions.Default, new RpcMethodRegistryBuilder().Build());
RpcParseContext context = new(RpcProtocol.Evm, RpcTransportKind.Http);

Handle("""{"jsonrpc":"2.0","id":1,"method":"eth_blockNumber","params":[]}"""u8);
Handle("""{"jsonrpc":"2.0","id":2,"method":"eth_chainId",}"""u8);
Handle("""{"jsonrpc":"2.0","id":3}"""u8);

void Handle(ReadOnlySpan<byte> body)
{
    RpcParseStatus status = parser.TryParseRequest(body, in context, out RpcEnvelope envelope, out _);

    // The envelope holds pooled buffers: dispose it on every path. Disposing a default envelope is safe.
    using (envelope)
    {
        if (status != RpcParseStatus.Success)
        {
            Console.WriteLine($"payload rejected: {status}");
            return;
        }

        for (int i = 0; i < envelope.Count; i++)
        {
            RpcMessage message = envelope[i];
            if (message.Status != RpcMessageStatus.Success)
            {
                // A failed message exposes no method; only its id is safe to use, for the error reply.
                Console.WriteLine($"message {i} rejected: {message.Status}");
                continue;
            }

            string method = Encoding.UTF8.GetString(envelope.GetMethodName(i));
            envelope.TryGetIdInt64(i, out long id);
            Console.WriteLine($"{message.Kind} id={id} method={method}");
        }
    }
}
```

Output:

```text
Request id=1 method=eth_blockNumber
payload rejected: InvalidJson
message 0 rejected: MissingMethod
```

The second payload fails as a whole (`InvalidJson`). The third is valid JSON, so the payload status is `Success`, but its only message fails with `MissingMethod`. Always check both: a payload status of `Success` does not mean every message succeeded.

## Parse with limits and a profile

Build an `RpcOptions` once, with your limits, profile, ingest time limits and a pool with a byte budget. `TryBuild` reports every configuration error at once instead of throwing. This example reads a request body from a `Stream`, as a web endpoint would, and rejects a batch above the configured size.

```csharp
using EccentricWare.Web3.RPC;
using EccentricWare.Web3.RPC.Buffers;
using EccentricWare.Web3.RPC.Ingest;
using EccentricWare.Web3.RPC.Methods;
using EccentricWare.Web3.RPC.Parsing;

RpcParserOptions request = RpcParserOptions.Default with
{
    Profile = RpcProfile.Strict,
    Dialect = RpcDialect.Geth, // the node the bytes will go to
    Limits = RpcParserLimits.Default with { MaxPayloadBytes = 1 << 20, MaxBatchItems = 2 },
};

if (!new RpcOptions.Builder()
        .UseRequest(request)
        .UseIngest(RpcIngestOptions.Default with { MaxReadDuration = TimeSpan.FromSeconds(10) })
        .UsePool(new RpcBufferPool(maxOutstandingBytes: 64L << 20))
        .TryBuild(out RpcOptions? options, out IReadOnlyList<string> errors))
{
    throw new InvalidOperationException(string.Join(Environment.NewLine, errors));
}

RpcParser parser = new(options, new RpcMethodRegistryBuilder().Build());

byte[] body = """
    [{"jsonrpc":"2.0","id":1,"method":"eth_chainId"},
     {"jsonrpc":"2.0","id":2,"method":"eth_chainId"},
     {"jsonrpc":"2.0","id":3,"method":"eth_chainId"}]
    """u8.ToArray();

using MemoryStream stream = new(body);
RpcParseResult result = await parser.ParseRequestAsync(
    stream, body.Length, new RpcParseContext(RpcProtocol.Evm, RpcTransportKind.Http), CancellationToken.None);

using (RpcEnvelope envelope = result.Envelope) // disposing a default envelope does nothing
{
    Console.WriteLine(result.Status);
}
```

Output:

```text
BatchTooLarge
```

Pass `null` as the declared length when the body is compressed or its length is unknown. [configuration.md](docs/guide/configuration.md) lists every option, the three profiles and all default limits.

## Write an error response

`RpcErrorWriter.TryWriteRejection` turns a parse result into the JSON-RPC error response, and tells you whether anything valid survived. For your own denials, write an error directly.

```csharp
using System.Buffers;
using System.Text;
using EccentricWare.Web3.RPC;
using EccentricWare.Web3.RPC.Methods;
using EccentricWare.Web3.RPC.Parsing;
using EccentricWare.Web3.RPC.Writing;

RpcParser parser = new(RpcOptions.Default, new RpcMethodRegistryBuilder().Build());
RpcParseContext context = new(RpcProtocol.Evm, RpcTransportKind.Http);
ArrayBufferWriter<byte> response = new();

RpcParseStatus status = parser.TryParseRequest(
    """{"jsonrpc":"2.0","id":1,"method":"eth_chainId",}"""u8, in context, out RpcEnvelope envelope, out _);

RpcWriteStatus written;
bool rejected;
int httpStatus;
using (envelope)
{
    written = RpcErrorWriter.TryWriteRejection(
        envelope, status, RpcErrorMapping.Default, response, out rejected, out httpStatus);
}

Console.WriteLine($"{written}, rejected={rejected}, HTTP {httpStatus}");
Console.WriteLine(Encoding.UTF8.GetString(response.WrittenSpan));

// A denial from your own policy: echo the id token and pick the code.
response.Clear();
new RpcErrorWriter(response).TryWriteError("7"u8, (int)RpcErrorCode.MethodNotFound, "Method not found"u8);
Console.WriteLine(Encoding.UTF8.GetString(response.WrittenSpan));
```

Output:

```text
Success, rejected=True, HTTP 400
{"jsonrpc":"2.0","id":null,"error":{"code":-32700,"message":"Parse error"}}
{"jsonrpc":"2.0","id":7,"error":{"code":-32601,"message":"Method not found"}}
```

If `written` is not `Success`, discard the output and answer with a generic 500 or 503. If `rejected` is `false`, at least one message is valid and the response is empty or covers only the failed items: apply your own policy before you forward anything. [errors-and-writers.md](docs/guide/errors-and-writers.md) has the full status-to-code table.

## Decide what to forward

The parser reports facts; your policy decides. A firewall should forward only methods it allows, and only bytes the parser fully inspected. This function allows a payload to go upstream as received only when every message succeeded, uses an allowed method and carries no flag that makes raw forwarding unsafe.

```csharp
using EccentricWare.Web3.RPC;
using EccentricWare.Web3.RPC.Methods;
using EccentricWare.Web3.RPC.Parsing;

RpcOptions options = RpcOptions.Default;
RpcParser parser = new(options, new RpcMethodRegistryBuilder().Build());
RpcParseContext context = new(RpcProtocol.Evm, RpcTransportKind.Http);

foreach (string json in new[]
{
    """{"jsonrpc":"2.0","id":1,"method":"eth_blockNumber","params":[]}""",
    """{"jsonrpc":"2.0","id":2,"method":"admin_peers","params":[]}""",
    """{"jsonrpc":"2.0","id":3,"method":"eth_chainId","method":"admin_peers"}""", // duplicate key
})
{
    parser.TryParseRequest(System.Text.Encoding.UTF8.GetBytes(json), in context, out RpcEnvelope envelope, out _);
    using (envelope)
    {
        Console.WriteLine($"{(CanForwardRaw(envelope, options.Request.Dialect) ? "forward" : "reject ")} {json}");
    }
}

static bool CanForwardRaw(RpcEnvelope envelope, RpcDialect dialect)
{
    // Not Success on the payload or any message means a failed item the node would still run.
    if (envelope.Status != RpcParseStatus.Success) return false;

    // OpaqueParams is set on every message (params are not inspected), so tolerate it for allowed methods only.
    RpcMessageFlags denied = (RpcFlagSets.InspectionIncomplete & ~RpcMessageFlags.OpaqueParams)
        | RpcFlagSets.Suspicious
        | RpcFlagSets.RawForwardingUnsafe(dialect);

    for (int i = 0; i < envelope.Count; i++)
    {
        RpcMessage message = envelope[i];
        if (message.Status != RpcMessageStatus.Success || (message.Flags & denied) != 0) return false;

        ReadOnlySpan<byte> method = envelope.GetMethodName(i);
        if (!method.SequenceEqual("eth_blockNumber"u8) && !method.SequenceEqual("eth_chainId"u8)) return false;
    }

    return true; // envelope.GetPayload() may now go upstream unchanged; copy it before disposing the envelope
}
```

Output:

```text
forward {"jsonrpc":"2.0","id":1,"method":"eth_blockNumber","params":[]}
reject  {"jsonrpc":"2.0","id":2,"method":"admin_peers","params":[]}
reject  {"jsonrpc":"2.0","id":3,"method":"eth_chainId","method":"admin_peers"}
```

The third payload is a decoy: a node that keeps the last duplicate key would run `admin_peers`. `Strict` rejects it as a `DuplicateMember` message, and the check above refuses the payload because that message failed. The [proxy guide](docs/guide/proxy-guide.md) builds this into a complete ASP.NET Core firewall: batches, notifications, re-framing, response caps, security checklist and the test results.

## Subscribe to events

The hub delivers parse outcomes (rejections, timeouts, suspicious input, exhausted budgets) to sinks you register. Sinks run synchronously on the request path, so keep them fast and non-throwing.

```csharp
using EccentricWare.Web3.RPC;
using EccentricWare.Web3.RPC.Diagnostics;
using EccentricWare.Web3.RPC.Methods;
using EccentricWare.Web3.RPC.Parsing;

if (!new RpcOptions.Builder()
        .UseEvents(new RpcEventHub.Builder().AddSink(new ConsoleSink()))
        .TryBuild(out RpcOptions? options, out IReadOnlyList<string> errors))
{
    throw new InvalidOperationException(string.Join(Environment.NewLine, errors));
}

RpcParser parser = new(options, new RpcMethodRegistryBuilder().Build());
RpcParseContext context = new(RpcProtocol.Evm, RpcTransportKind.Http);

parser.TryParseRequest("""{"jsonrpc":"2.0","id":1,"method":"eth_chainId",}"""u8, in context, out RpcEnvelope envelope, out _);
envelope.Dispose();

sealed class ConsoleSink : IRpcEventSink
{
    public bool IsEnabled(RpcEventLevel level, RpcEventCategory category) => level >= RpcEventLevel.Warning;

    public void OnEvent(in RpcEvent e)
    {
        // RpcEvent is a ref struct: its spans are valid only inside this call. FormatMessage does not allocate.
        Span<char> text = stackalloc char[512];
        Console.WriteLine(text[..e.FormatMessage(text)].ToString());
    }
}
```

Output (the exchange id and duration vary):

```text
PayloadRejected (1001) Warning Ingest exchange=1 status=Parse:12 code=-32700 http=400 bytes=48 duration=16.418ms
```

Add your own events with `RpcEventHub.Emit`, using an id from `RpcEventId.MinConsumerId` (60000) up. See [events.md](docs/guide/events.md) for the catalogue, levels, rate limiting and a logging sink.

## Key concepts

- **Dispose every envelope.** `RpcEnvelope` is a 16-byte handle to pooled buffers. Dispose it on every path, including failed parses. A leaked envelope holds its buffers and byte budget until the garbage collector finalises it. After `Dispose`, a stale handle throws `ObjectDisposedException`, but a span you took earlier points into recycled memory: copy what you keep (`CopyTo`) or send it before disposal. [memory-and-lifetime.md](docs/guide/memory-and-lifetime.md) explains ownership.
- **Pool once.** Each `RpcBufferPool` keeps its own state and buffers and never trims them. Create one per process or listener, with `maxOutstandingBytes` set. `RpcBufferPool.Shared`, which `RpcOptions.Default` uses, has no byte budget, so set your own for anything exposed to the network.
- **Treat input as hostile.** A payload status of `Success` does not make every message valid, and a failed message exposes no method or params. Read the flags: `Compatible` and `Permissive` accept constructs that nodes read differently, and mark them. Forward raw bytes only under the rules in the [consumer contract](src/EccentricWare.Web3.RPC/README.md#consumer-contract).
- **Set limits for your traffic.** Defaults are 4 MiB payloads, 100-item batches, depth 32, 64 members per object, 128-byte ids and methods, and 16 params. Lower them. Add ingest time and data-rate limits for streamed bodies. The library never decompresses.
- **Compare enums for equality.** Statuses, flags and values are not ordered. `RpcEventLevel` is the one exception.
- **Share parsers, options and pools; give each envelope one owner.** `RpcParser`, `RpcOptions`, `RpcEventHub` and `RpcBufferPool` are thread-safe. An envelope belongs to one request path at a time: it may cross an `await`, but spans taken from it may not. See the threading model in [architecture.md](docs/guide/architecture.md).

## Documentation

| Guide | Covers |
| --- | --- |
| [Guide index](docs/guide/README.md) | Reading order for all guides |
| [Architecture](docs/guide/architecture.md) | Components, data flow, roadmap |
| [Parsing](docs/guide/parsing.md) | Ingest, tokeniser, request walk, fail-closed behaviour |
| [Configuration](docs/guide/configuration.md) | Options, limits, profiles, dialects |
| [Errors and writers](docs/guide/errors-and-writers.md) | Statuses, error codes, rejection writers |
| [Events](docs/guide/events.md) | Hub, sinks, catalogue, rate limiting |
| [Memory and lifetime](docs/guide/memory-and-lifetime.md) | Pools, buffers, envelope ownership |
| [Proxy guide](docs/guide/proxy-guide.md) | A firewall in front of a node |
| [Package README](src/EccentricWare.Web3.RPC/README.md) | Consumer contract and dependency warning |
| [Design specification](docs/design-spec.md) | The full design; `§` references in code point here |

## Contributing

Build, test, fuzzing, benchmark, CI and release instructions are in [docs/maintenance.md](docs/maintenance.md). [docs/maintenance/development.md](docs/maintenance/development.md) covers conventions and how to change behaviour safely.

## Licence

GPL-3.0. See [LICENSE](LICENSE).
