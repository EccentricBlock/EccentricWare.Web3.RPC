# Configuration

This guide covers every setting in version 0.1.0. Checked against the source at version 0.1.0. The code is authoritative. Items marked "from Pn" exist only in the [design specification](../design-spec.md) and arrive in phase n.

## RpcOptions

`RpcOptions` (`src/EccentricWare.Web3.RPC/Core/RpcOptions.cs`) is an immutable, thread-safe aggregate that the parser, writers and (later) transports share (§4.6). Build it with `RpcOptions.Builder`, or use `RpcOptions.Default`.

| Builder method | Sets | Default |
| --- | --- | --- |
| `UseRequest(RpcParserOptions)` | `Request`: request parser settings | `RpcParserOptions.Default` |
| `UseResponse(RpcParserOptions)` | `Response`: validated in 0.1.0, enforced from P5 | `RpcParserOptions.ResponseDefault` |
| `UseIngest(RpcIngestOptions)` | `Ingest`: body-stream buffering and time limits | `RpcIngestOptions.Default` |
| `UsePool(RpcBufferPool)` | `Pool`: every rented buffer and the budget | `RpcBufferPool.Shared` |
| `UseEvents(RpcEventHub.Builder)` | `Events`: built on every successful `TryBuild` | A hub with no sinks |
| `UseTimeProvider(TimeProvider)` | `Time`: deadlines, data rate, event timestamps | `TimeProvider.System` |

`TryBuild(out RpcOptions? options, out IReadOnlyList<string> errors)` never throws on a configuration error. Setters accept anything, null included; `TryBuild` checks everything at once and returns one message per failure.

| Check | Message prefix |
| --- | --- |
| Every member non-null | `Request is null.`, `Pool is null.`, ... |
| `RpcParserOptions`: profile set, dialect defined, limits and EVM limits valid | `Request.`, `Response.` |
| `Response.Limits.MaxBatchItems` at least `Request.Limits.MaxBatchItems` | `Response.Limits.MaxBatchItems` |
| `RpcIngestOptions` ranges | `Ingest.` |
| A hub builder clock, if set, is the same instance as `Time` | `Events uses a different TimeProvider` |

```csharp
RpcParserOptions request = RpcParserOptions.Default with
{
    Profile = RpcProfile.Compatible with { AllowDuplicateBatchIds = false },
    Limits = RpcParserLimits.Default with { MaxPayloadBytes = 1 << 20, MaxBatchItems = 50 },
};

bool built = new RpcOptions.Builder()
    .UseRequest(request)
    .UseIngest(RpcIngestOptions.Default with { MaxReadDuration = TimeSpan.FromSeconds(10) })
    .TryBuild(out RpcOptions? options, out IReadOnlyList<string> errors);

if (!built)
{
    foreach (string error in errors)
    {
        Console.Error.WriteLine(error);
    }
}
```

A `MaxDepth` of 0 and a zero `MaxReadDuration` produce:

```text
Request.Limits.MaxDepth must be at least 1; it is 0.
Ingest.MaxReadDuration must be from 00:00:00.0000001 to 49.17:02:47.2940000; it is 00:00:00.
```

Two types outside `TryBuild` throw `ArgumentOutOfRangeException` or `ArgumentNullException` on bad arguments: the `RpcBufferPool` constructor and the `RpcEventHub.Builder` methods.

## RpcParserOptions

`RpcParserOptions` (`src/EccentricWare.Web3.RPC/Parsing/RpcParserOptions.cs`) holds the settings for one direction. Change members with a `with` expression.

| Member | `Default` (requests) | `ResponseDefault` (responses) |
| --- | --- | --- |
| `Profile` | `RpcProfile.Strict` | `RpcProfile.Strict` (request-side rows until the response profile, from P5) |
| `Dialect` | `RpcDialect.Unknown` | `RpcDialect.Unknown` |
| `Limits` | `RpcParserLimits.Default` | `RpcParserLimits.ResponseDefault` |
| `Evm` | `EvmLimits.Default`: validated, enforced from P3 | Same |
| `TypedDataLimits` | From P4 | From P4 |

`IsValid` checks the per-direction rules that `TryBuild` applies, without allocating. Only `TryBuild` checks the response batch limit against the request one.

## RpcProfile presets

`RpcProfile` (`src/EccentricWare.Web3.RPC/Parsing/RpcProfile.cs`) is a sealed record of booleans. `false` rejects the construct with the status shown; `true` accepts it with the stated handling and sets the flag shown. Override single rows with `with`, for example `RpcProfile.Compatible with { AllowDuplicateBatchIds = false }`.

| Option | Strict | Compatible | Permissive | `false` gives | `true` does |
| --- | --- | --- | --- | --- | --- |
| `AllowLeadingBom` | false | true | true | `BomNotAllowed` (payload) | Strips it; envelope flag `BomStripped` |
| `AllowMissingJsonRpc` | false | true | true | `MissingJsonRpc` | Flag `JsonRpcMissing` |
| `AllowNonStandardJsonRpc` | false | false | true | `InvalidJsonRpc` | Flag `JsonRpcInvalid` |
| `AllowUnknownEnvelopeMembers` | false | true | true | `UnknownMember` | Ignores it; flag `UnknownMembers` |
| `AllowEscapedMethod` | false | true | true | `MethodEscaped` | Unescapes it; flag `MethodEscaped` |
| `AllowNonAsciiMethod` | false | true | true | `MethodNotAscii` | Flag `MethodNotAscii`; the method matches nothing |
| `AllowNullParams` | false | true | true | `InvalidParamsShape` | Treats it as absent, as geth does; flag `ParamsNull` |
| `AllowScalarParams` | false | false | true | `InvalidParamsShape` | No extraction; flag `ParamsScalar` |
| `AllowObjectParams` | false | true | true | `InvalidParamsShape` | EVM only: no extraction; flag `ParamsNotExtracted` |
| `IsolateNonObjectBatchItems` | false | true | true | Payload `InvalidItem` | Failure stays on the `NotAnObject` item |
| `IsolateFailingBatchItems` | false | true | true | Payload `InvalidItem` | Failure stays on the object item |
| `AllowDuplicateBatchIds` | false | true | true | Payload `DuplicateId` | Accepts; `DuplicateIdInBatch` is set in every profile |
| `AllowNullId` | false | true | true | `NullId` | Flag `IdNull` |
| `AllowNonIntegralId` | false | true | true | `IdNotIntegral` | Flag `IdNotIntegral` |
| `AllowOpaqueFoldDuplicates` | false | true | true | `DuplicateKey` | Accepts; `OpaqueFoldDuplicate` is set in every profile |

`AllowOpaqueFoldDuplicates` is not a §6.5 row; §6.1 gives its rule. Notifications are not an option: every profile allows and flags them.

The §6.5 method-level rows are not options yet:

| §6.5 row | Arrives |
| --- | --- |
| Method folds to a registered name | From P2 |
| Fewer or more params than the schema; unknown, folded or escaped keys and values in validated objects; grammar failures; the `0X` prefix | From P3 |
| Typed-data JSON numbers above 2⁵³−1 | From P4 |

Every `true` in `Compatible` or `Permissive` either reads the same on every node or sets a flag in `RpcFlagSets.RawForwardingUnsafe` or `InspectionIncomplete` (§15.3).

## RpcDialect and RpcDialectInfo

A dialect names the node that raw-forwarded bytes go to (§6.6). It never relaxes an invariant. `RpcDialectInfo.For(dialect)` returns its rules without allocating.

| `RpcDialect` | `RawForwardingSafeFlags` | `AcceptsGoFoldKeyBytes` | `VerifiedAgainst` |
| --- | --- | --- | --- |
| `Unknown` (default) | None | false: any key byte at or above 0x80 gives `NonAsciiKey` | null |
| `Geth` | `KeyFoldVariant` | true: `ſ` and `K` only | `geth v1.17.10` |
| `Nethermind`, `Reth`, `Erigon`, `Besu` | None | false | null (unverified) |

`RpcFlagSets.RawForwardingUnsafe(dialect)` returns `KeyFoldVariant | UnknownKeys | UnknownMembers`, minus `KeyFoldVariant` for `Geth`. In 0.1.0 no validated objects exist, so nothing sets `KeyFoldVariant` (from P3); the practical `Geth` effect is accepting `ſ` and `K` in envelope keys. Use `Unknown` for older releases of a pinned node.

## RpcParserLimits

`RpcParserLimits` (`src/EccentricWare.Web3.RPC/Parsing/RpcParserLimits.cs`) is a `readonly record struct`; `default(RpcParserLimits)` is invalid. Response values are validated in 0.1.0 but enforced only with the response parser (from P5).

| Limit | Request | Response | Breach | Enforced from |
| --- | --- | --- | --- | --- |
| `MaxPayloadBytes` | 4 MiB | 32 MiB | `PayloadTooLarge` | 0.1.0 |
| `MaxArenaBytes` | 8 MiB | 16 MiB | `ArenaExhausted` | 0.1.0 |
| `MaxDepth` | 32 | 64 | `DepthExceeded` | 0.1.0 |
| `MaxDepthCeiling` | 32 (unused) | 4,096 | n/a | From P5 |
| `EffectiveDepthCeiling` (computed) | max(`MaxDepth`, `MaxDepthCeiling`) | Same | n/a | From P5 |
| `MaxBatchItems` | 100 | 1,000 | `BatchTooLarge` | 0.1.0 |
| `MaxMembersPerObject` | 64 | 65,536 | `TooManyMembers` | 0.1.0, every object |
| `MaxMapEntries` | 1,024 | 1,024 (unused) | `NestedLimitExceeded` | From P3 |
| `MaxNestedDocuments` | 8 | 8 (unused) | n/a | From P4 |
| `MaxInjectedJsonBytes` | 1 MiB | 1 MiB | `ArgumentException` | From P5 |
| `MaxIdBytes` | 128 | 128 | `IdTooLong` | 0.1.0 |
| `MaxMethodBytes` | 128 | 128 | `MethodTooLong` | 0.1.0 |
| `MaxParams` | 16 | 16 (unused) | `ParamsLimitExceeded` | 0.1.0 |
| `MaxFieldsPerMessage` | 64 | 64 (unused) | `TooManyFields` | From P3 |
| `MaxKeyBytes` | 1,024 | 1,024 | `KeyTooLong` | 0.1.0 |

Validation (`IsValid`):

- payload, depth, batch items, members, id, method and key limits at least 1;
- arena, map entries, nested documents, injected JSON, params and fields at least 0 (0 allows none);
- `MaxDepth` and `MaxDepthCeiling` from 1 to 4,096;
- `MaxPayloadBytes + MaxArenaBytes` below 2³⁰ (`MaxAddressSpaceBytes`).

The arena counts reserved chunk capacity, so usable arena bytes can be about a quarter below `MaxArenaBytes`. `EvmLimits` (access lists, blobs, filters, simulate calls, withdrawals) are validated now and enforced from P3.

## RpcIngestOptions

`RpcIngestOptions` (`src/EccentricWare.Web3.RPC/Ingest/RpcIngestOptions.cs`) applies to `ParseRequestAsync` only (§5.6).

| Option | Default | Valid range | Controls |
| --- | --- | --- | --- |
| `InitialBufferBytes` | 16 KiB | ≥ 1 | First buffer when no length is declared, capped by `TrustDeclaredLengthUpTo` and the limit |
| `TrustDeclaredLengthUpTo` | 64 KiB | ≥ 1 | Largest declared length allocated up front |
| `MaxReadDuration` | 30 s | > 0, ≤ 4,294,967,294 ms | Whole-read deadline (`PayloadTimeout`) |
| `MinDataRateBytesPerSecond` | 4 KiB/s | ≥ 0; 0 disables | Average and sliding-window rate (`PayloadTimeout`) |
| `DataRateGracePeriod` | 2 s | 0 to the same maximum | Time before the rate applies |

The sliding window (2 s, in 250 ms steps) is fixed, not an option.

## RpcBufferPool

`RpcBufferPool` (`src/EccentricWare.Web3.RPC/Buffers/RpcBufferPool.cs`) rents every buffer under one budget (§5.5). `new RpcBufferPool()` matches `RpcBufferPool.Shared`. Share one instance.

| Parameter | Default | Range | Controls |
| --- | --- | --- | --- |
| `smallPool` | A pool the instance owns (exact, striped, one class per power of two from 16 bytes to 1 MiB) | Any `ArrayPool<byte>` | Buffers up to 1 MiB. With C = `envelopeStateCapacity`, the default keeps at most `max(C, min(4C, 4 MiB / class length))` arrays per class, so at least one per pooled state, and never trims. A supplied pool replaces it and keeps its own retention; the zero-allocation guarantee needs it to be exact: `ArrayPool<byte>.Create` pools qualify, `ArrayPool<byte>.Shared` does not |
| `maxOutstandingBytes` | `long.MaxValue` (unlimited) | > 0 | Budget of live rented bytes, charged by array length. With a budget, the default small pool also keeps no more than this many bytes |
| `largeBufferRetention` | 4 | 0 to 1,024 | Arrays kept per power-of-two class from 2 MiB |
| `maxRetainedBufferBytes` | 32 MiB | 2 MiB to 1 GiB | Largest class kept after return; larger arrays go to the GC |
| `clearOnReturn` | true | | Zeroes the used region on return |
| `envelopeStateCapacity` | 4 × `ProcessorCount` | 1 to 1,048,576 | Pooled envelope states; parsing allocates nothing while live envelopes stay at or below it |

The AppContext switch `EccentricWare.Web3.RPC.PoisonReturnedBuffers` fills returned arrays with `0xDB` instead of zeroing; it defaults to on in Debug builds of the library and off in Release builds, and each pool reads it once, at construction.

A pooled envelope state also keeps spilled table arrays for its next tenant: up to 128 KiB per array and 32 MiB across the pool. These limits are fixed, not options ([memory-and-lifetime.md](memory-and-lifetime.md)).

Sizing:

| Question | Guidance |
| --- | --- |
| What does one request cost? | The payload rounded up to a power of two (in-memory sources; borrowed memory costs nothing), or the stream buffer (starting at `min(declared, 64 KiB)`, or 16 KiB with no declared length, then doubling). Add arena chunks (from 4 KiB) for derived bytes such as an escaped method, and duplicate-key storage beyond a per-state baseline. Worst case at request defaults: about 28 MiB, made of the 4 MiB payload, up to 16 MiB of arena arrays (the 8 MiB limit counts reserved chunk capacity, and each chunk is rented rounded up to a power of two) and about 8 MiB of duplicate-key storage including growth ([§5.8](../design-spec.md#58-memory-bound)) |
| What does stream growth add? | Each doubling holds the old and new buffer at once: 6 MiB at the last step to 4 MiB |
| How large a budget? | Peak concurrent requests × typical cost, plus headroom for the large requests you accept at once. A refusal fails closed: `ResourceExhausted` (payload) or `ArenaExhausted` (message). A budget of N × 28.3 MiB never refuses N concurrent maximum-size request parses (§5.8). Retention is capped separately from the live budget, so the memory one pool holds can approach twice the budget plus the large-pool and table retention (§5.8) |
| What stays charged? | Live envelopes until `Dispose`, and quarantined stream buffers until the stream lets go |
| How much idle memory is retained? | Three parts, none of which trims. Large pool: up to `largeBufferRetention` × the sum of classes from 2 MiB to `maxRetainedBufferBytes`, 4 × (2 + 4 + 8 + 16 + 32) MiB = 248 MiB at defaults. Default small pool: the historical peak of live buffers, at most Σ `max(C, min(4C, 4 MiB / length))` × length over the classes from 16 bytes to 1 MiB: 136 MiB at C = 64 (the default on 16 cores), 520 MiB at C = 256, 1,032 MiB at C = 512 and 2,056 MiB at C = 1,024, and never more than `maxOutstandingBytes`. Spilled tables kept by pooled states: at most 32 MiB. Retained arrays are not charged to the budget. A request-only 0.1.0 deployment can set `maxRetainedBufferBytes` to 8 MiB, the request `MaxArenaBytes` (at most 56 MiB retained), so a large arena chunk is kept too; a power of two at or above `MaxPayloadBytes` (4 MiB, at most 24 MiB retained) keeps only the payload classes (§5.8) |
| `envelopeStateCapacity`? | Peak concurrent live envelopes. Above it each extra envelope allocates one state |
| `clearOnReturn`? | Keep it true: a returned array goes back to a pool that hands it to the next renter, possibly another client's request, so uncleared request bytes would reach it. A supplied `ArrayPool<byte>.Shared` is also process-wide |

## Event hub builder

`RpcEventHub.Builder` (`src/EccentricWare.Web3.RPC/Diagnostics/RpcEventHub.cs`) configures the hub that `RpcOptions` builds.

| Method | Default | Notes |
| --- | --- | --- |
| `AddSink(IRpcEventSink)` | No sinks: every event disabled | Delivered in registration order; null throws |
| `SetLevel(RpcEventId, RpcEventLevel)` | Catalogue levels (§13.4) | Catalogue ids only; others throw |
| `SetRateLimit(int)` | 100 per second per id, `Warning` and below | 0 unlimited; above 10,000,000 throws. Suppression summaries arrive as 9001 |
| `IncludeUnlistedMethodNames(bool)` | false: names delivered empty | Names are escaped and cut to 64 bytes (§13.5) |
| `UseTimeProvider(TimeProvider)` | Unset, meaning `TimeProvider.System` | Leave unset under `RpcOptions`; `TryBuild` applies `Time` |

A sink must be thread-safe, fast and non-throwing (§4.5). The hub asks `IsEnabled` at build time to compute its mask, and contains sink exceptions as event 9002. Default levels for every event, parse events included, are in the [event catalogue](events.md#event-catalogue).

```csharp
internal sealed class ConsoleSink : IRpcEventSink
{
    public bool IsEnabled(RpcEventLevel level, RpcEventCategory category) => level >= RpcEventLevel.Warning;

    public void OnEvent(in RpcEvent e)
    {
        Span<char> line = stackalloc char[512];
        int written = e.FormatMessage(line);
        Console.WriteLine(line[..written].ToString());
    }
}
```

## Recommended configurations

### Strict public firewall

Untrusted clients, raw forwarding to any node, bounded memory.

```csharp
RpcParserOptions request = RpcParserOptions.Default with
{
    Profile = RpcProfile.Strict,
    Dialect = RpcDialect.Unknown,

    // Keep MaxPayloadBytes at 4 MiB if you accept blob transactions (about 1.6 MiB in hex, §6.2).
    Limits = RpcParserLimits.Default with { MaxBatchItems = 20 },
};

RpcIngestOptions ingest = RpcIngestOptions.Default with
{
    MaxReadDuration = TimeSpan.FromSeconds(10),
    MinDataRateBytesPerSecond = 8 * 1024,
};

// 1 GiB of live buffers across all requests; a state pool sized for the expected concurrency.
// The default small pool may also retain up to 1 GiB of idle buffers, capped separately from the live budget.
RpcBufferPool pool = new(maxOutstandingBytes: 1L << 30, maxRetainedBufferBytes: 4L << 20, envelopeStateCapacity: 1_024);

RpcEventHub.Builder events = new RpcEventHub.Builder()
    .AddSink(new ConsoleSink())
    .SetRateLimit(50);

if (!new RpcOptions.Builder()
        .UseRequest(request)
        .UseIngest(ingest)
        .UsePool(pool)
        .UseEvents(events)
        .TryBuild(out RpcOptions? options, out IReadOnlyList<string> errors))
{
    throw new InvalidOperationException(string.Join(Environment.NewLine, errors));
}
```

### Internal trusted proxy

Known clients, a geth upstream, large batches.

```csharp
RpcParserOptions request = RpcParserOptions.Default with
{
    Profile = RpcProfile.Compatible,
    Dialect = RpcDialect.Geth,

    // geth's own batch limit; the response default (1,000) still covers it.
    Limits = RpcParserLimits.Default with { MaxBatchItems = 1_000 },
};

if (!new RpcOptions.Builder()
        .UseRequest(request)
        .UsePool(new RpcBufferPool(maxOutstandingBytes: 4L << 30))
        .TryBuild(out RpcOptions? options, out IReadOnlyList<string> errors))
{
    throw new InvalidOperationException(string.Join(Environment.NewLine, errors));
}
```

`Compatible` isolates failing batch items and accepts constructs that set `RawForwardingUnsafe` flags; the [consumer contract summary](proxy-guide.md#consumer-contract-summary) says what to forward.
