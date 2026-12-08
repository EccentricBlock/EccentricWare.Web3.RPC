using EccentricWare.Web3.RPC.Diagnostics;

namespace EccentricWare.Web3.RPC.Tests.Diagnostics;

[TestClass]
public sealed class RpcEventContainmentTests
{
    // Re-entrant sinks

    [TestMethod]
    [DataRow(RpcEventLevel.Error, RpcEventHub.DefaultRateLimit)]
    [DataRow(RpcEventLevel.Warning, RpcEventHub.DefaultRateLimit)]
    [DataRow(RpcEventLevel.Warning, 0)]
    [DataRow(RpcEventLevel.Error, 0)]
    public void ReentrantSink_DepthIsBounded(RpcEventLevel level, int rateLimit)
    {
        var sink = new ReentrantSink(level);
        RpcEventHub hub = new RpcEventHub.Builder().AddSink(sink).SetRateLimit(rateLimit).UseTimeProvider(new ManualTimeProvider()).Build();
        sink.Hub = hub;

        Assert.IsTrue(hub.Emit(EventFactory.Consumer(level: level)));

        Assert.AreEqual(RpcEventHub.MaxDeliveryDepth, sink.MaxDepthSeen, "one nested event is delivered, deeper ones are not");
        Assert.AreEqual(RpcEventHub.MaxDeliveryDepth, sink.Calls);
        Assert.AreEqual(1, hub.NestedEventsDropped);
        Assert.AreEqual(1, sink.RejectedEmits, "Emit reports the dropped nested event as false");
        Assert.IsFalse(sink.Runaway, "recursion was cut off by the hub, not by the test's safety stop");
    }

    [TestMethod]
    public void NestedFault_CountCarriesIntoTheNextReport()
    {
        // The thrower faults twice per emit: once on the nested event (depth 2, where a report cannot be delivered)
        // and once on the outer event (depth 1). Both faults must appear in the one report.
        var time = new ManualTimeProvider();
        var reentrant = new ReentrantSink(RpcEventLevel.Error);
        var observer = new RecordingSink("o");
        RpcEventHub hub = new RpcEventHub.Builder().AddSink(reentrant).AddSink(new ThrowingSink()).AddSink(observer)
            .UseTimeProvider(time).Build();
        reentrant.Hub = hub;

        hub.Emit(EventFactory.Consumer(level: RpcEventLevel.Error));
        time.Advance(TimeSpan.FromMinutes(1));
        hub.Emit(EventFactory.Consumer(level: RpcEventLevel.Error));

        RecordedEvent[] reports = observer.Received.Where(e => e.Id == RpcEventId.EventSinkFaulted).ToArray();
        Assert.HasCount(2, reports, "one report per minute, none suppressed by a dropped nested report");
        Assert.AreEqual(hub.SinkFaultCount, reports.Sum(r => r.Count), "every fault is counted in a report");
        Assert.AreEqual(4, hub.SinkFaultCount);
    }

    [TestMethod]
    public void NestedEvent_DoesNotConsumeADueSummary()
    {
        var time = new ManualTimeProvider();
        var reentrant = new ReentrantSink(RpcEventLevel.Warning) { Active = false };
        var observer = new RecordingSink("o");
        RpcEventHub hub = new RpcEventHub.Builder().AddSink(reentrant).AddSink(observer).UseTimeProvider(time).Build();
        reentrant.Hub = hub;

        for (int i = 0; i < 150; i++)
        {
            hub.PublishLibrary(RpcEventId.PayloadRejected);
        }

        time.Advance(TimeSpan.FromSeconds(10));
        reentrant.Active = true;
        hub.Emit(EventFactory.Consumer(level: RpcEventLevel.Error));

        RecordedEvent summary = observer.Received.Single(e => e.Id == RpcEventId.EventsSuppressed);
        Assert.AreEqual(RpcEventId.PayloadRejected, summary.RelatedId);
        Assert.AreEqual(50, summary.Count);
    }

    [TestMethod]
    public void ReentrantSink_DepthResetsBetweenEmits()
    {
        var sink = new ReentrantSink(RpcEventLevel.Error);
        RpcEventHub hub = new RpcEventHub.Builder().AddSink(sink).Build();
        sink.Hub = hub;

        for (int i = 0; i < 5; i++)
        {
            hub.Emit(EventFactory.Consumer(level: RpcEventLevel.Error));
        }

        Assert.AreEqual(5 * RpcEventHub.MaxDeliveryDepth, sink.Calls);
        Assert.AreEqual(5, hub.NestedEventsDropped);
    }

    [TestMethod]
    public void ReentrantSink_AcrossTwoHubs_IsBoundedToo()
    {
        var first = new ReentrantSink(RpcEventLevel.Error);
        var second = new ReentrantSink(RpcEventLevel.Error);
        RpcEventHub a = new RpcEventHub.Builder().AddSink(first).Build();
        RpcEventHub b = new RpcEventHub.Builder().AddSink(second).Build();
        first.Hub = b;
        second.Hub = a;

        a.Emit(EventFactory.Consumer(level: RpcEventLevel.Error));

        Assert.AreEqual(1, first.Calls);
        Assert.AreEqual(1, second.Calls);
        Assert.IsFalse(first.Runaway || second.Runaway);
    }

    [TestMethod]
    public void ThrowingSink_FaultReportStillDelivered_AtDepthOne()
    {
        var observer = new RecordingSink("o");
        RpcEventHub hub = new RpcEventHub.Builder().AddSink(new ThrowingSink()).AddSink(observer).Build();

        hub.Emit(EventFactory.Consumer(level: RpcEventLevel.Error));

        Assert.AreEqual(1, observer.Received.Count(e => e.Id == RpcEventId.EventSinkFaulted), "the report is one level deep");
        Assert.AreEqual(0, hub.NestedEventsDropped);
    }

    // Throwing clock

    [TestMethod]
    [DataRow(RpcEventLevel.Warning, RpcEventHub.DefaultRateLimit)]
    [DataRow(RpcEventLevel.Error, RpcEventHub.DefaultRateLimit)]
    [DataRow(RpcEventLevel.Warning, 0)]
    public void ThrowingClock_DropsTheEventWithoutThrowing(RpcEventLevel level, int rateLimit)
    {
        var sink = new RecordingSink("a");
        RpcEventHub hub = new RpcEventHub.Builder().AddSink(sink).SetRateLimit(rateLimit).UseTimeProvider(new ThrowingTimeProvider()).Build();

        Assert.IsFalse(hub.Emit(EventFactory.Consumer(level: level)));
        hub.PublishLibrary(RpcEventId.PayloadRejected);

        Assert.IsEmpty(sink.Log);
        Assert.AreEqual(2, hub.ClockFaultCount);
    }

    [TestMethod]
    public void ThrowingClock_WithExplicitTimestampAndNoLimiter_StillDelivers()
    {
        var sink = new RecordingSink("a");
        RpcEventHub hub = new RpcEventHub.Builder().AddSink(sink).SetRateLimit(0).UseTimeProvider(new ThrowingTimeProvider()).Build();

        Assert.IsTrue(hub.Emit(EventFactory.Consumer() with { Timestamp = DateTimeOffset.UnixEpoch }));

        Assert.HasCount(1, sink.Log);
        Assert.AreEqual(0, hub.ClockFaultCount);
    }

    [TestMethod]
    public void ThrowingClock_OnTheSinkFaultPath_IsContained()
    {
        var observer = new RecordingSink("o");
        RpcEventHub hub = new RpcEventHub.Builder().AddSink(new ThrowingSink()).AddSink(observer).SetRateLimit(0)
            .UseTimeProvider(new ThrowingTimeProvider()).Build();

        Assert.IsTrue(hub.Emit(EventFactory.Consumer() with { Timestamp = DateTimeOffset.UnixEpoch }));

        Assert.AreEqual(1, hub.SinkFaultCount);
        Assert.AreEqual(1, hub.ClockFaultCount, "the fault report needs the clock; it is skipped");
        Assert.AreEqual(1, observer.Received.Count(), "the original event still reached the other sink");
    }

    // Builder

    [TestMethod]
    public void SetRateLimit_RejectsMoreThanOnePerTick()
    {
        var builder = new RpcEventHub.Builder();

        Assert.AreEqual(10_000_000, builder.SetRateLimit(10_000_000).Build().RateLimit);
        Assert.ThrowsExactly<ArgumentOutOfRangeException>(() => builder.SetRateLimit(10_000_001));
        Assert.ThrowsExactly<ArgumentOutOfRangeException>(() => builder.SetRateLimit(int.MaxValue));
    }

    /// <summary>Emits another event of the same level from inside every delivery.</summary>
    private sealed class ReentrantSink(RpcEventLevel level) : IRpcEventSink
    {
        // Safety stop so a regression fails the test instead of overflowing the stack and killing the test host.
        private const int SafetyDepth = 50;
        private int _depth;

        public RpcEventHub? Hub { get; set; }

        public int Calls { get; private set; }

        public int MaxDepthSeen { get; private set; }

        public int RejectedEmits { get; private set; }

        public bool Active { get; set; } = true;

        public bool Runaway { get; private set; }

        public bool IsEnabled(RpcEventLevel eventLevel, RpcEventCategory category) => true;

        public void OnEvent(in RpcEvent e)
        {
            Calls++;
            _depth++;
            MaxDepthSeen = Math.Max(MaxDepthSeen, _depth);
            try
            {
                if (_depth >= SafetyDepth)
                {
                    Runaway = true;
                    return;
                }

                if (Active && Hub is not null && !Hub.Emit(EventFactory.Consumer(level: level)))
                {
                    RejectedEmits++;
                }
            }
            finally
            {
                _depth--;
            }
        }
    }

    private sealed class ThrowingTimeProvider : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => throw new InvalidOperationException("clock fault");

        public override long GetTimestamp() => throw new InvalidOperationException("clock fault");
    }
}
