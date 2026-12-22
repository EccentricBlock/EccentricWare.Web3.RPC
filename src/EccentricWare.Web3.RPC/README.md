# EccentricWare.Web3.RPC

Allocation-free JSON-RPC 2.0 request codec for EVM nodes, with fail-closed parsing of untrusted input. It validates and
describes a payload; your code decides what to forward. The interception pipeline and the HTTP and WebSocket
transports are not in this package yet.

## Status

Version 0.1.0 covers the request side only:

- request parsing, with limits, profiles and dialects;
- error and batch writers;
- the event hub and parse events.

It does not yet classify methods, forward requests or provide transports; later versions will add them. The API may
still change before 1.0.

## Usage

```csharp
using System.Buffers;
using EccentricWare.Web3.RPC;
using EccentricWare.Web3.RPC.Methods;
using EccentricWare.Web3.RPC.Parsing;
using EccentricWare.Web3.RPC.Writing;

// Build once and reuse: a parser is safe to share across threads.
RpcOptions options = RpcOptions.Default;
RpcParser parser = new(options, new RpcMethodRegistryBuilder().Build());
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

    // Otherwise at least one message is valid. This version has no canonical forwarding, so a message with a
    // RawForwardingUnsafe flag is rejected; failed items are dropped by re-framing (see the consumer contract).
    RpcMessageFlags rawUnsafe = RpcFlagSets.RawForwardingUnsafe(options.Request.Dialect);
    bool forwardRaw = status == RpcParseStatus.Success;
    for (int i = 0; i < envelope.Count; i++)
    {
        RpcMessage message = envelope[i];
        if (message.Status != RpcMessageStatus.Success || (message.Flags & rawUnsafe) != 0)
        {
            // Never forwarded: answer it with an error (a failed message keeps its id for that). For a failed
            // message, RpcErrorMapping.GetCode(envelope, i) gives the code TryWriteRejection would write.
            forwardRaw = false;
            continue;
        }

        // Rules 6 and 7: forward only methods you allow, and only the inspection gaps you accept. In this version every
        // method is Unlisted and every message carries OpaqueParams, so the allowlist is what admits a message.
        ReadOnlySpan<byte> method = envelope.GetMethodName(i);
        RpcMessageFlags notAccepted = (RpcFlagSets.InspectionIncomplete & ~RpcMessageFlags.OpaqueParams) | RpcFlagSets.Suspicious;
        if (!IsAllowed(method) || (message.Flags & notAccepted) != 0)
        {
            forwardRaw = false;
            continue;
        }

        ReadOnlySpan<byte> item = envelope.Slice(message.Range); // what a re-framed body is built from
    }

    // forwardRaw: the body may go upstream exactly as received. With ParseRequestAsync, start from
    // result.AllMessagesSucceeded instead of the status.
    if (forwardRaw)
    {
        ReadOnlySpan<byte> raw = envelope.GetPayload(); // the received bytes; send or copy them before disposal
    }
}

// Your policy: an exact allowlist of method names.
static bool IsAllowed(ReadOnlySpan<byte> method) =>
    method.SequenceEqual("eth_blockNumber"u8) || method.SequenceEqual("eth_chainId"u8);
```

## Consumer contract

This version parses requests and writes error responses. It has no forward builder, canonicaliser or batch merger;
those arrive in a later version. Until then:

1. **Forward only messages whose `Status` is `Success`, from payloads whose status is `Success`.** A failed message
   exposes no method and no params, only a valid id for the error reply. Never forward its bytes.
2. **Forward the payload's bytes as they are (raw) only when `RpcParseResult.AllMessagesSucceeded` is true** (for the
   synchronous overloads: the payload status and every message status are `Success`) **and no message has a flag in
   `RpcFlagSets.RawForwardingUnsafe(dialect)`**, where `dialect` is the `Dialect` of the parser options you parsed with.
   A `Compatible` or `Permissive` batch forwarded raw would carry its failed items to the node.
   `RpcEnvelope.GetPayload()` returns the received bytes; rules 3, 6 and 7 must hold for every message too. Those
   bytes include any byte-order mark, which `Compatible` and `Permissive` accept and skip; a node that refuses one
   rejects the forwarded body, which fails closed.
3. **Reject every message that carries a `RawForwardingUnsafe` flag.** This version has no canonical forwarding, which is the
   only safe way to forward such a message; it arrives in a later version.
4. **To drop failed items, re-frame:** build a new body from the `Range` slices of the remaining `Success` messages (a
   single object, or an array for a batch) and answer the others yourself, or reject the payload. A `Range` slice is the
   message's raw bytes, so re-framing removes failed items but never makes a flagged message safe.
5. `RpcErrorWriter.TryWriteRejection` returning `rejected == false` means a valid message survives. It does not mean the
   payload is safe to forward raw: apply rules 2 to 4.
6. Reject messages whose `MethodFlags` contain `Unlisted` unless you allow them explicitly. In this version every method is
   unlisted.
7. Reject, or handle specially, messages with any flag in `RpcFlagSets.InspectionIncomplete`, such as `OpaqueParams` or
   `ParamsNotExtracted`.
8. Compare flags and enum values for equality; never rely on enum order.
9. Keep a borrowed payload unmodified until the envelope is disposed.
10. Do not dispose an envelope from a finaliser (or from work a finaliser starts); dispose it from ordinary code. The
    library tolerates it without pooling: a state the collector has already found unreachable is released but never
    reused, so its own pending finaliser cannot touch another request. It still costs a new state later, and the
    envelope holds its buffers and budget until the collector runs.

## Memory and pooling

- **One pool per process or listener.** Each `RpcBufferPool` keeps its own pooled envelope states and buffers, and never
  trims them. Create one per process or per listener and share it; never create one per connection or request.
- **Retention follows the peak, within a cap.** A pool keeps only buffers that came back to it, so its retained memory
  is the historical peak of buffers live at the same time. With C = `EnvelopeStateCapacity` (default 4 × processor
  count), the default small-buffer pool keeps at most `max(C, min(4C, 4 MiB / size))` buffers per power-of-two size up to
  1 MiB: at worst about C × 2 MiB, which is 136 MiB at C = 64 and 2,056 MiB at C = 1,024. `maxOutstandingBytes` caps it
  too: the small pool never keeps more than that. It is also the budget for outstanding rents, so a tight value makes
  parses fail with `ResourceExhausted` once the live buffers reach it.
- **Table-retention budget.** A pooled state also keeps its message, field and other side tables, up to 128 KiB each,
  within a fixed 32 MiB per pool. Past that, tables fall back to the shared .NET array pool, and allocation-free parsing
  under contention is no longer guaranteed for them.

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
