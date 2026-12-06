# EccentricWare.Web3.RPC

Allocation-free JSON-RPC 2.0 codec for EVM nodes, with fail-closed parsing of untrusted input. Later versions add an
interception pipeline and HTTP/WebSocket transports.

## Status

Version 0.1.0 (phase P1) covers the request side only:

- request parsing, with limits, profiles and dialects;
- error and batch writers;
- the event hub and parse events.

It does not yet classify methods, forward requests or provide transports; later phases add them. The API may break
before 1.0.

## Usage

```csharp
using System.Buffers;
using EccentricWare.Web3.RPC;
using EccentricWare.Web3.RPC.Methods;
using EccentricWare.Web3.RPC.Parsing;
using EccentricWare.Web3.RPC.Writing;

// Build once and reuse: a parser is safe to share across threads.
RpcParser parser = new(RpcOptions.Default, new RpcMethodRegistryBuilder().Build());
RpcParseContext context = new(RpcProtocol.Evm, RpcTransportKind.Http);

byte[] body = """{"jsonrpc":"2.0","id":1,"method":"eth_blockNumber","params":[]}"""u8.ToArray();
RpcParseStatus status = parser.TryParseRequest(body, in context, out RpcEnvelope envelope, out _);

// The envelope holds pooled buffers: always dispose it.
using (envelope)
{
    // When nothing in the payload survives, this writes the JSON-RPC error response and sets rejected.
    ArrayBufferWriter<byte> response = new();
    RpcWriteStatus written = RpcErrorWriter.TryWriteRejection(
        envelope, status, RpcErrorMapping.Default, response, out bool rejected, out int httpStatus);
    if (written != RpcWriteStatus.Success)
    {
        // The response could not be written (rejected is true): discard any partial output and forward nothing.
        return;
    }

    if (rejected)
    {
        // Send response.WrittenSpan with httpStatus, and forward nothing.
        return;
    }

    // Otherwise read the messages. Act only on those whose Status is Success; see the consumer contract.
    for (int i = 0; i < envelope.Count; i++)
    {
        if (envelope[i].Status == RpcMessageStatus.Success)
        {
            ReadOnlySpan<byte> method = envelope.GetMethodName(i);
            ReadOnlySpan<byte> id = envelope.GetIdToken(i);
        }
    }
}
```

## Consumer contract

<!-- CONSUMER-CONTRACT-PLACEHOLDER: replace this whole section body, this comment included. scripts/publish.sh refuses to release a package whose README still contains this marker. -->
> **Placeholder.** The consumer contract text is inserted here before release. Do not publish this README while this
> placeholder remains.

## Dependency warning: EF Core arrives transitively

This package depends on `EccentricWare.Web3.DataTypes` 2.1.0, which declares a dependency on Entity Framework Core.
Installing this package therefore also brings in these 10 packages, although this library never uses them:

- `Microsoft.EntityFrameworkCore` 10.0.15
- `Microsoft.EntityFrameworkCore.Abstractions` 10.0.15
- `Microsoft.Extensions.Caching.Abstractions` 10.0.15
- `Microsoft.Extensions.Caching.Memory` 10.0.15
- `Microsoft.Extensions.DependencyInjection` 10.0.15
- `Microsoft.Extensions.DependencyInjection.Abstractions` 10.0.15
- `Microsoft.Extensions.Logging` 10.0.15
- `Microsoft.Extensions.Logging.Abstractions` 10.0.15
- `Microsoft.Extensions.Options` 10.0.15
- `Microsoft.Extensions.Primitives` 10.0.15

Check them against the versions your application already uses. The dependency goes away when
`EccentricWare.Web3.DataTypes` ships without EF Core.

## Licence

GNU General Public License version 3. See the `LICENSE` file in the package.
