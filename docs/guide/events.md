# Events

This guide covers the in-process event channel of version 0.1.0: `RpcEventHub`, `IRpcEventSink`, the event catalogue, rate limiting, fault containment and privacy. Checked against the source at version 0.1.0. The code is authoritative; the relevant part of the [design specification](../design-spec.md) is §13. Anything marked "from Pn" exists only in the specification.

Types live in `EccentricWare.Web3.RPC.Diagnostics` (`src/EccentricWare.Web3.RPC/Diagnostics/`). The other §13.1 channels (`RpcEventSource`, `Meter`, `ActivitySource`) are not in 0.1.0: metrics and activities from P6, `EventSource` from P8.

## Event flow

```mermaid
flowchart TD
    P[RpcParser: payload outcome known] --> PE{hub enabled for this id?}
    PE -- no --> PN[nothing built]
    PE -- yes --> DEPTH
    K[Consumer calls Emit] --> KV{id 60000 or more, Consumer category, defined level?}
    KV -- no --> KF[Emit returns false]
    KV -- yes --> KE{IsEnabled level and Consumer?}
    KE -- no --> KT[Emit returns false, nothing delivered]
    KE -- yes --> DEPTH{delivery depth below 2?}
    DEPTH -- no --> DROP[dropped, Emit returns false]
    DEPTH -- yes --> CLOCK{TimeProvider read succeeds?}
    CLOCK -- no --> DROP
    CLOCK -- yes --> RATE{level above Warning, or token left in the bucket?}
    RATE -- no --> SUP[counted as suppressed, Emit returns false]
    RATE -- yes --> SAN[stamp Timestamp and TraceId, sanitise MethodName, clear Excerpt]
    SAN --> SINKS[each sink in order: IsEnabled, then OnEvent. Emit returns true if an OnEvent returned]
    SINKS -- sink throws --> FAULT[EventSinkFaulted 9002 to the other sinks, once a minute per sink]
    SINKS --> DUE{summary due?}
    SUP --> DUE
    DUE -- yes --> SUM[EventsSuppressed 9001 per bucket]
```

## Hub, sinks and `IRpcEventSink`

```csharp
public interface IRpcEventSink
{
    bool IsEnabled(RpcEventLevel level, RpcEventCategory category);
    void OnEvent(in RpcEvent e);
}
```

| Rule | Detail |
| --- | --- |
| Threading | One sink instance serves every thread. Implementations must be thread-safe (§4.5). |
| Delivery | Synchronous, on the thread that parsed or emitted, in registration order. `OnEvent` must be fast, non-blocking and must not throw. |
| Lifetime | `RpcEvent` is a `ref struct`. Its spans (`MethodName`, `Excerpt`) are valid only during `OnEvent`; copy what you keep. |
| Mask | `Build()` asks each sink `IsEnabled` for every level and category and stores the union as a mask. The hub asks again before each delivery, so a sink can narrow at run time. It cannot widen the mask, which is the union of every sink's build-time answers. |
| Level values | `RpcEventLevel` matches `Microsoft.Extensions.Logging.LogLevel` (`Trace` 0 to `Critical` 5), so a cast converts it. |
| Text | `RpcEvent.FormatMessage(Span<char>)` writes a one-line summary without allocating and stops at the last whole field that fits. |

### `RpcEventHub.Builder`

| Method | Default | Behaviour |
| --- | --- | --- |
| `AddSink(IRpcEventSink)` | No sinks | Delivery follows the order of calls. A sink added twice gets two slots, throttled and reported separately. Null throws. |
| `SetLevel(RpcEventId, RpcEventLevel)` | Catalogue level | Catalogue ids only; other ids and undefined levels throw `ArgumentOutOfRangeException`. Raising an id above `Warning` also exempts it from rate limiting. |
| `SetRateLimit(int)` | 100 (`RpcEventHub.DefaultRateLimit`) | Events per second per id, for `Warning` and below. 0 means unlimited. Values outside 0 to 10,000,000 throw. |
| `IncludeUnlistedMethodNames(bool)` | `false` | See the privacy rules. |
| `UseTimeProvider(TimeProvider)` | Unset, meaning `TimeProvider.System` | Clock for timestamps, rate limiting and fault throttling. Null throws. |
| `Build()` | | Copies the configuration; later builder changes do not reach built hubs. The builder is not thread-safe; the hub is. |

Through `RpcOptions.Builder.UseEvents`, the hub runs on `RpcOptions.Time`. Leave the hub builder's clock unset: a different `TimeProvider` instance makes `TryBuild` fail with "Events uses a different TimeProvider from Time" (`src/EccentricWare.Web3.RPC/Core/RpcOptions.cs`). `TryBuild` builds a fresh hub each time and leaves your hub builder unchanged.

Hub members: `Disabled` (no sinks), `RateLimit`, `IncludeUnlistedMethodNames`, `IsEnabled(level, category)`, `Emit(in RpcEvent)`, and the static `NextExchangeId()`. The parser takes an exchange id from `NextExchangeId()` when `RpcParseContext.ExchangeId` is 0.

### Example: a logging sink

The package has no logging dependency (§13.3). This sink uses `Microsoft.Extensions.Logging.Abstractions` from your application. `ILogger.Log` allocates a string per event, so keep the minimum level high on hot paths; the queued `RpcChannelEventSink` arrives from P6.

```csharp
using EccentricWare.Web3.RPC;
using EccentricWare.Web3.RPC.Diagnostics;
using Microsoft.Extensions.Logging;

public sealed class LoggerEventSink(ILogger logger, RpcEventLevel minimum) : IRpcEventSink
{
    // RpcEventLevel values match LogLevel, so a cast maps them.
    public bool IsEnabled(RpcEventLevel level, RpcEventCategory category) =>
        level >= minimum && logger.IsEnabled((LogLevel)level);

    public void OnEvent(in RpcEvent e)
    {
        Span<char> text = stackalloc char[512];
        int length = e.FormatMessage(text); // no allocation; stops at the last whole field that fits
        logger.Log((LogLevel)e.Level, new EventId(e.Id.Value, e.Id.ToString()), e.Exception, "{RpcEvent}", new string(text[..length]));
    }
}

public static class HubExample
{
    public static RpcOptions Build(ILogger logger)
    {
        RpcEventHub.Builder events = new RpcEventHub.Builder()
            .AddSink(new LoggerEventSink(logger, RpcEventLevel.Information))
            .SetLevel(RpcEventId.UnlistedMethod, RpcEventLevel.Debug) // every method is unlisted in 0.1.0
            .SetRateLimit(50)
            .IncludeUnlistedMethodNames(false);

        if (!new RpcOptions.Builder().UseEvents(events).TryBuild(out RpcOptions? options, out IReadOnlyList<string> errors))
        {
            throw new InvalidOperationException(string.Join(" ", errors));
        }

        return options;
    }

    // A consumer event: id 60000 or more, category Consumer.
    public static bool ReportDenied(RpcEventHub hub, long exchangeId)
    {
        if (!hub.IsEnabled(RpcEventLevel.Warning, RpcEventCategory.Consumer))
        {
            return false;
        }

        return hub.Emit(new RpcEvent(new RpcEventId(60001), RpcEventLevel.Warning, RpcEventCategory.Consumer)
        {
            ExchangeId = exchangeId,
            HttpStatus = 403,
        });
    }
}
```

A parse of `{"jsonrpc":"2.0","id":1,"method":"m",}` through these options logs this (exchange id and duration vary):

```text
PayloadRejected (1001) Warning Ingest exchange=9 status=Parse:12 code=-32700 http=400 bytes=38 duration=0.007ms
```

`Emit` accepts consumer events only: an id of 60000 or more (`RpcEventId.MinConsumerId`), `RpcEventCategory.Consumer` and a defined level. It never throws. It returns `true` only when the event was delivered: at least one sink's `OnEvent` received it and returned without throwing (§13.3). It returns `false` when it rejects the event as invalid, and whenever the event is not delivered: no sink wants its level and category, every sink's `IsEnabled` declines it at delivery, the rate limiter suppresses it, it is nested too deep, the clock throws, or every sink that takes it throws.

## Event catalogue

Taken from `RpcEventCatalogue` (`src/EccentricWare.Web3.RPC/Diagnostics/RpcEventCatalogue.cs`, internal): 37 ids, each with a matching static property on `RpcEventId`. Levels are defaults. Emission sites: `RpcParseEvents.Parsed` and `RpcParseEvents.IngestFailed` (`src/EccentricWare.Web3.RPC/Parsing/RpcParseEvents.cs`) for 1001 to 2001, and the hub itself for 9001 and 9002. No other id has an emission site in 0.1.0.

| Id | Name | Level | Category | When it fires | Emitted in 0.1.0? |
| --- | --- | --- | --- | --- | --- |
| 1001 | `PayloadRejected` | Warning | Ingest | Payload status is not `Success`, ingest failures included. Carries status, code, HTTP, bytes, count, duration. | yes |
| 1002 | `MessageRejected` | Information | Parse | Per message whose status is not `Success`. Carries status, code and flags; no method, no id. | yes |
| 1003 | `SuspiciousInput` | Warning | Parse | Per message carrying a flag in `RpcFlagSets.Suspicious`, failed messages included. | yes |
| 1004 | `PayloadParsed` | Debug | Parse | After every parse that reaches a status, ingest failures included. Status, bytes, count, duration (the walk only; 0 after an ingest failure). | yes |
| 1005 | `IngestTimeout` | Warning | Ingest | Stream ingest ends in `PayloadTimeout`. | yes |
| 1006 | `ResourceExhausted` | Warning | Resources | Once per payload on a budget refusal: payload `ResourceExhausted`, or a walk refusal reported as `ArenaExhausted` with the first refused message and a count. | yes |
| 2001 | `UnlistedMethod` | Information | Classification | Per `Success` message with a decoded method that matched no descriptor. The 0.1.0 registry is empty, so every valid message with a method. | yes |
| 2002 | `MethodFoldVariant` | Warning | Classification | Fold-variant method name. | from P2 |
| 2003 | `UndecidedMessage` | Warning | Disposition | Undecided at merge time. | from P5 |
| 3001 | `RequestSent` | Debug | Transport | Upstream send started. | from P6 |
| 3002 | `ResponseReceived` | Debug | Transport | Upstream response parsed. | from P6 |
| 3003 | `TransportFailed` | Error | Transport | Transport failure not covered by 3004 to 3006. | from P6 |
| 3004 | `UpstreamTimeout` | Warning | Transport | Upstream `Timeout`. | from P6 |
| 3005 | `ResponseTooLarge` | Warning | Transport | Upstream `ResponseTooLarge`. | from P6 |
| 3006 | `HttpStatusError` | Warning | Transport | Non-2xx HTTP status. | from P6 |
| 4001 | `CorrelationFailed` | Error | Correlation | `Mismatch`, `Ambiguous`, `UnexpectedBody`, `RegistryMismatch`. | from P5 |
| 4002 | `UpstreamBatchRejected` | Warning | Correlation | Upstream rejected a whole batch. | from P5 |
| 4003 | `UpstreamTruncated` | Warning | Correlation | Upstream cut a batch off with -32002 or -32003. | from P5 |
| 4004 | `LateResponse` | Information | Correlation | WebSocket response for a cancelled or timed-out call. | from P7 |
| 4005 | `ForwardFailed` | Warning | Correlation | Merger substituted an error for a forwarded message. | from P5 |
| 5001 | `WebSocketConnected` | Information | WebSocket | Connection opened. | from P7 |
| 5002 | `WebSocketClosed` | Information | WebSocket | Close code and reason; the emitter raises abnormal closes to Warning. | from P7 |
| 5003 | `WebSocketReconnecting` | Warning | WebSocket | Attempt number and delay. | from P7 |
| 5004 | `MessageTooLarge` | Warning | WebSocket | Close 1009. | from P7 |
| 5005 | `BackpressureOverflow` | Warning | WebSocket | Inbound or outbound queue overflow. | from P7 |
| 5006 | `SubscriptionCreated` | Debug | Subscription | Subscription created. | from P7 |
| 5007 | `SubscriptionLost` | Warning | Subscription | Reconnect or upstream error. | from P7 |
| 5008 | `NotificationDropped` | Information | Subscription | Backpressure or interceptor drop. | from P7 |
| 5009 | `UnknownSubscription` | Warning | Subscription | Notification for an unregistered id. | from P7 |
| 5010 | `UnattributedError` | Warning | WebSocket | Upstream error frame with `id: null`. | from P7 |
| 5011 | `CallOutcomeUnknown` | Warning | WebSocket | Sent call failed by disconnect. | from P7 |
| 6001 | `InterceptorFaulted` | Error | Pipeline | Interceptor threw; exception attached. | from P5 |
| 6002 | `InterceptorTimedOut` | Warning | Pipeline | Interceptor exceeded its budget. | from P5 |
| 6003 | `MessageRejectedByInterceptor` | Information | Pipeline | Disposition changed to `Reject`. | from P5 |
| 6004 | `ResponseMutated` | Debug | Pipeline | Response action other than `Continue`. | from P5 |
| 9001 | `EventsSuppressed` | Warning | Diagnostics | Rate-limit summary per bucket. | yes |
| 9002 | `EventSinkFaulted` | Error | Diagnostics | A sink threw. | yes |

Parse events fire once per subject after the outcome is known, never per token. Order: for each message in index order 2001, 1002, 1003; then 1006, 1001, 1004. An ingest failure gives 1005 or 1006, then 1001 and 1004. A parse that ends in an exception (caller cancellation, an unmapped stream exception) emits nothing.

## Rate limiting and `EventsSuppressed`

| Aspect | Behaviour (`RpcEventHub.cs`, `RpcEventRateLimiter.cs`) |
| --- | --- |
| Scope | One token bucket per catalogue id. All consumer events share one extra bucket. |
| Levels | `Warning` and below, by effective level. `Error` and `Critical` pass unlimited. |
| Capacity | `SetRateLimit(n)` refills n tokens per second, with a burst of up to n. |
| Suppression | A suppressed event is counted, not delivered, and `Emit` returns `false`. |
| Summary | The first suppression schedules a summary 10 s later. The hub runs no timer: the first enabled event of any id or level at or after that time triggers one `EventsSuppressed` (9001) per bucket with a non-zero count, after that event's delivery. |
| Summary fields | `Count` is the suppressed count; `RelatedId` is the suppressed id, or empty for the consumer bucket. Summaries bypass the limiter. |
| Clock steps | If the wall clock steps back by more than one second's window plus 1 s, the bucket restarts from the new time. If it steps back by more than the 10 s summary period plus 1 s, a pending summary fires early. |

Example with `SetRateLimit(2)` on a fake clock: five Warning events at once deliver two and suppress three. An Error event 11 s later is delivered, then `EventsSuppressed (9001) Warning Diagnostics count=3` follows it.

## Sink fault containment

The hub wraps each sink's `IsEnabled` and `OnEvent` in a `try`/`catch` during delivery.

| Case | Result |
| --- | --- |
| Sink throws during delivery | Fault counted. `EventSinkFaulted` (9002, Error) goes to every other sink, at most once a minute per registration slot. It carries `Exception`, `RelatedId` (the event being delivered), `Count` (faults since the last report), and the exchange, connection and message index of the faulted event. |
| Sink throws while receiving a 9002 | Counted, not reported again. |
| Fault at maximum depth | Not reported; the count carries into the next report. |
| Sink `IsEnabled` throws in `Build()` | Treated as "wants everything", so the fault surfaces on delivery. |
| `TimeProvider` throws | The event is dropped and `Emit` returns `false`. |
| Every sink that takes a consumer event throws | No sink received it, so `Emit` returns `false`. One sink that returns normally is enough for `true`. |

The remaining sinks still receive the original event. The `ew.rpc.events.sink_faults` metric comes from P6; 0.1.0 keeps the count internally.

## Re-entrancy depth guard

A sink that emits from inside `OnEvent` re-enters the hub on the same thread. A thread-static counter allows two nested deliveries (`MaxDeliveryDepth = 2` in `RpcEventHub.cs`): the event, plus one event a sink raises while receiving it. An emit at depth 2 is dropped before it takes a rate-limit token, and `Emit` returns `false`. The nested event reaches every sink before the outer event continues to the later sinks.

## `TraceId` from `Activity.Current`

When the emitter leaves `TraceId` at its default, the hub copies `Activity.Current?.TraceId` at delivery. The parser leaves it unset, so parse events carry the trace of the activity current on the parsing thread. The read is an async-local access and allocates nothing when no activity exists. The hub also stamps `Timestamp` from its clock when the emitter left it unset; one clock read per event drives both the stamp and the rate limiter.

## Privacy rules

| Rule | Mechanism |
| --- | --- |
| No event carries a failed message's method (§13.5) | The parser stores a failed message with an empty method range and no method id, so 1002, and 1003 for a failed message, have no name to carry. This holds with `IncludeUnlistedMethodNames` on. |
| 1002 carries no id | The event has no id field. |
| Unlisted names are off by default | An event whose `MethodId` is `None` with a non-empty `MethodName` is delivered with the name empty. Consumer events get the same treatment. |
| Unlisted names, when included, are escaped and truncated | `"` and `\` get a backslash. Code points in Cc, Cf, Co, Cn, Zl and Zp become `\uXXXX` (a surrogate pair above U+FFFF). Each invalid UTF-8 byte becomes `\xHH`. The result is cut at 64 bytes without splitting a code point or an escape. |
| No payload excerpts | The hub clears `Excerpt` on every event. `IncludeExcerpts` and `MaxExcerptBytes` with `RpcRedactor` come from P5, and no excerpt will ever be produced for a failed message. |
| Exceptions | Attached as they are. Their authors own the message content. |

Example: method `ab"c` + U+202E + 80 × `x` (a `Permissive` profile allowing escaped and non-ASCII methods), with names included, gives `method=ab\"c\u202e` followed by 53 `x`, exactly 64 bytes.

Registered methods carry no name in 0.1.0 either; the registry's canonical name arrives with P2.

## Performance

From [`docs/benchmarks/p1-results.md`](../benchmarks/p1-results.md), measured on the P1 build, version 0.1.0 (§18 rows, BenchmarkDotNet `DefaultJob`, consumer `Emit` through the public API):

| Case | Mean | Allocated | §18 target |
| --- | --- | --- | --- |
| Disabled hub, `IsEnabled` | 0.006 ns | 0 B | |
| Disabled hub, `Emit` | 1.37 ns | 0 B | at most 2 ns |
| No-op sink, Warning delivered | 40.9 ns | 0 B | at most 50 ns |
| No-op sink, Error | 38.4 ns | 0 B | |
| No-op sink, Warning rate-limited | 24.7 ns | 0 B | |

Library events check `IsEnabled` per id before building anything, so a hub with no sinks costs one mask test per id. The parser measures a duration only when 1001 or 1004 is enabled.

## Where the spec and the code differ

| Spec | Code at 0.1.0 |
| --- | --- |
| §13.2: `MethodName` holds registered names | Registered methods carry no name until P2. With the empty registry no method is registered, so no event carries one. |
