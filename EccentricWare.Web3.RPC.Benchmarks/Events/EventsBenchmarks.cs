using BenchmarkDotNet.Attributes;
using EccentricWare.Web3.RPC.Diagnostics;

namespace EccentricWare.Web3.RPC.Benchmarks.Events;

/// <summary>
/// Spec §17.6 <c>Events</c> suite against the §18 targets: an event with disabled sinks at most 2 ns, an event delivered
/// to a no-op sink at most 50 ns, 0 bytes allocated. The channel-sink case waits for <c>RpcChannelEventSink</c>
/// (deferred until after P1). Benchmarks see only the public API, so they emit consumer events; the library's
/// catalogue path differs by one id-to-row lookup.
/// </summary>
[MemoryDiagnoser]
public class EventsBenchmarks
{
    private static readonly RpcEventId ConsumerId = new(60001);

    private readonly RpcEventHub _disabled = RpcEventHub.Disabled;

    // §18 headline: a Warning event that takes a token and is delivered. The clock moves one second per read, so the
    // bucket is always full and nothing is suppressed, while the real clock cost and the token CAS stay on the path.
    private readonly RpcEventHub _noOpSink = new RpcEventHub.Builder().AddSink(new NoOpSink())
        .SetRateLimit(10_000_000).UseTimeProvider(new AdvancingClock()).Build();

    // Variant: an Error event on the default limiter. Never limited, so it skips the token CAS.
    private readonly RpcEventHub _noOpSinkError = new RpcEventHub.Builder().AddSink(new NoOpSink()).Build();

    // The default limit (100/s) suppresses almost every iteration: the steady state under a log flood.
    private readonly RpcEventHub _noOpSinkFlooded = new RpcEventHub.Builder().AddSink(new NoOpSink()).Build();

    /// <summary>The mask check a caller makes before building an event.</summary>
    [Benchmark]
    public bool DisabledIsEnabled() => _disabled.IsEnabled(RpcEventLevel.Warning, RpcEventCategory.Consumer);

    /// <summary>Building and emitting an event that no sink wants.</summary>
    [Benchmark]
    public bool DisabledEmit() => _disabled.Emit(new RpcEvent(ConsumerId, RpcEventLevel.Warning, RpcEventCategory.Consumer) { ExchangeId = 1 });

    /// <summary>Check, build, rate-limit (token taken), timestamp and deliver to one no-op sink.</summary>
    [Benchmark]
    public bool NoOpSinkEmit() => _noOpSink.IsEnabled(RpcEventLevel.Warning, RpcEventCategory.Consumer)
        && _noOpSink.Emit(new RpcEvent(ConsumerId, RpcEventLevel.Warning, RpcEventCategory.Consumer) { ExchangeId = 1 });

    /// <summary>The same with an Error event, which the limiter never limits.</summary>
    [Benchmark]
    public bool NoOpSinkEmitError() => _noOpSinkError.IsEnabled(RpcEventLevel.Error, RpcEventCategory.Consumer)
        && _noOpSinkError.Emit(new RpcEvent(ConsumerId, RpcEventLevel.Error, RpcEventCategory.Consumer) { ExchangeId = 1 });

    /// <summary>A Warning event that the rate limiter suppresses.</summary>
    [Benchmark]
    public bool NoOpSinkEmitSuppressed() => _noOpSinkFlooded.IsEnabled(RpcEventLevel.Warning, RpcEventCategory.Consumer)
        && _noOpSinkFlooded.Emit(new RpcEvent(ConsumerId, RpcEventLevel.Warning, RpcEventCategory.Consumer) { ExchangeId = 1 });

    private sealed class NoOpSink : IRpcEventSink
    {
        public bool IsEnabled(RpcEventLevel level, RpcEventCategory category) => true;

        public void OnEvent(in RpcEvent e)
        {
        }
    }

    /// <summary>The system clock plus an offset that grows by one second per call (benchmark only).</summary>
    private sealed class AdvancingClock : TimeProvider
    {
        private long _offsetTicks;

        public override DateTimeOffset GetUtcNow()
        {
            _offsetTicks += TimeSpan.TicksPerSecond;
            return System.GetUtcNow().AddTicks(_offsetTicks);
        }
    }
}
