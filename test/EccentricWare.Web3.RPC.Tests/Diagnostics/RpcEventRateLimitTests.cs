using EccentricWare.Web3.RPC.Diagnostics;

namespace EccentricWare.Web3.RPC.Tests.Diagnostics;

[TestClass]
public sealed class RpcEventRateLimitTests
{
    [TestMethod]
    [DataRow(RpcEventLevel.Trace)]
    [DataRow(RpcEventLevel.Debug)]
    [DataRow(RpcEventLevel.Information)]
    [DataRow(RpcEventLevel.Warning)]
    public void WarningAndBelow_LimitedTo100PerSecondPerId(RpcEventLevel level)
    {
        var time = new ManualTimeProvider();
        var sink = new CountingSink();
        RpcEventHub hub = new RpcEventHub.Builder().AddSink(sink).UseTimeProvider(time)
            .SetLevel(RpcEventId.PayloadRejected, level).Build();

        Publish(hub, RpcEventId.PayloadRejected, 150);
        Assert.AreEqual(100, sink.Count, "burst of one second");

        time.Advance(TimeSpan.FromMilliseconds(500));
        Publish(hub, RpcEventId.PayloadRejected, 100);
        Assert.AreEqual(150, sink.Count, "half a second refills 50");

        time.Advance(TimeSpan.FromSeconds(1));
        Publish(hub, RpcEventId.PayloadRejected, 150);
        Assert.AreEqual(250, sink.Count, "a full second refills 100, never more");
    }

    [TestMethod]
    public void SustainedRate_Is100PerSecond()
    {
        var time = new ManualTimeProvider();
        var sink = new CountingSink();
        RpcEventHub hub = new RpcEventHub.Builder().AddSink(sink).UseTimeProvider(time).Build();

        // 1,000 events per second for 10 s, after the initial burst of 100.
        for (int ms = 0; ms < 10_000; ms++)
        {
            Publish(hub, RpcEventId.SuspiciousInput, 1);
            time.Advance(TimeSpan.FromMilliseconds(1));
        }

        Assert.IsInRange(1099, 1101, sink.Count);
    }

    [TestMethod]
    [DataRow(RpcEventLevel.Error)]
    [DataRow(RpcEventLevel.Critical)]
    public void ErrorAndAbove_Unlimited(RpcEventLevel level)
    {
        var sink = new CountingSink();
        RpcEventHub hub = new RpcEventHub.Builder().AddSink(sink).UseTimeProvider(new ManualTimeProvider())
            .SetLevel(RpcEventId.PayloadRejected, level).Build();

        Publish(hub, RpcEventId.PayloadRejected, 5000);
        Publish(hub, RpcEventId.TransportFailed, 5000);

        Assert.AreEqual(10_000, sink.Count);
    }

    [TestMethod]
    public void ErrorDefault_LoweredToWarning_BecomesLimited()
    {
        var sink = new CountingSink();
        RpcEventHub hub = new RpcEventHub.Builder().AddSink(sink).UseTimeProvider(new ManualTimeProvider())
            .SetLevel(RpcEventId.TransportFailed, RpcEventLevel.Warning).Build();

        Publish(hub, RpcEventId.TransportFailed, 500);

        Assert.AreEqual(100, sink.Count);
    }

    [TestMethod]
    public void Buckets_AreIndependentPerId()
    {
        var sink = new CountingSink();
        RpcEventHub hub = new RpcEventHub.Builder().AddSink(sink).UseTimeProvider(new ManualTimeProvider()).Build();

        Publish(hub, RpcEventId.PayloadRejected, 300);
        Publish(hub, RpcEventId.SuspiciousInput, 300);
        Publish(hub, RpcEventId.MessageRejected, 300);

        Assert.AreEqual(300, sink.Count);
    }

    [TestMethod]
    public void ConsumerIds_ShareOneBucket()
    {
        var sink = new CountingSink();
        RpcEventHub hub = new RpcEventHub.Builder().AddSink(sink).UseTimeProvider(new ManualTimeProvider()).Build();

        for (int i = 0; i < 300; i++)
        {
            hub.Emit(EventFactory.Consumer(60000 + (i % 3)));
        }

        Publish(hub, RpcEventId.PayloadRejected, 10);
        for (int i = 0; i < 50; i++)
        {
            hub.Emit(EventFactory.Consumer(61000, RpcEventLevel.Error));
        }

        Assert.AreEqual(100 + 10 + 50, sink.Count);
    }

    [TestMethod]
    [DataRow(0, 1000)]
    [DataRow(1, 1)]
    [DataRow(5, 5)]
    [DataRow(7, 7)]
    public void SetRateLimit_ChangesTheBurst(int perSecond, int expected)
    {
        var sink = new CountingSink();
        RpcEventHub hub = new RpcEventHub.Builder().AddSink(sink).UseTimeProvider(new ManualTimeProvider()).SetRateLimit(perSecond).Build();

        Publish(hub, RpcEventId.PayloadRejected, 1000);

        Assert.AreEqual(expected, sink.Count);
        Assert.AreEqual(perSecond, hub.RateLimit);
    }

    [TestMethod]
    public void RateLimit_HoldsUnderConcurrency()
    {
        var sink = new CountingSink();
        RpcEventHub hub = new RpcEventHub.Builder().AddSink(sink).UseTimeProvider(new ManualTimeProvider()).Build();
        ConcurrentRun.OnThreads(8, _ => Publish(hub, RpcEventId.PayloadRejected, 10_000));

        Assert.AreEqual(100, sink.Count, "exactly one burst, whatever the interleaving");
    }

    // EventsSuppressed

    [TestMethod]
    public void EventsSuppressed_CarriesCountsPerId_After10Seconds()
    {
        var time = new ManualTimeProvider();
        var sink = new RecordingSink("a");
        RpcEventHub hub = new RpcEventHub.Builder().AddSink(sink).UseTimeProvider(time).Build();

        Publish(hub, RpcEventId.PayloadRejected, 150);
        Publish(hub, RpcEventId.SuspiciousInput, 130);
        for (int i = 0; i < 120; i++)
        {
            hub.Emit(EventFactory.Consumer(60000 + i));
        }

        Assert.IsEmpty(Summaries(sink), "no summary before 10 s");

        time.Advance(TimeSpan.FromSeconds(10) - TimeSpan.FromTicks(1));
        Publish(hub, RpcEventId.PayloadRejected, 1);
        Assert.IsEmpty(Summaries(sink), "one tick short of 10 s");

        time.Advance(TimeSpan.FromTicks(1));
        Publish(hub, RpcEventId.MessageRejected, 1);

        RecordedEvent[] summaries = Summaries(sink);
        Assert.HasCount(3, summaries);
        Assert.IsTrue(summaries.All(s => s.Level == RpcEventLevel.Warning && s.Category == RpcEventCategory.Diagnostics));
        Assert.AreEqual(50, summaries.Single(s => s.RelatedId == RpcEventId.PayloadRejected).Count);
        Assert.AreEqual(30, summaries.Single(s => s.RelatedId == RpcEventId.SuspiciousInput).Count);
        Assert.AreEqual(20, summaries.Single(s => s.RelatedId == default).Count, "the shared consumer bucket");
        Assert.AreEqual(time.GetUtcNow(), summaries[0].Timestamp);
    }

    [TestMethod]
    public void EventsSuppressed_RepeatsEvery10Seconds_WhileSuppressionLasts_ThenStops()
    {
        var time = new ManualTimeProvider();
        var sink = new RecordingSink("a");
        RpcEventHub hub = new RpcEventHub.Builder().AddSink(sink).UseTimeProvider(time).SetRateLimit(10).Build();

        // 30 events per second for 25 s: 20 suppressed each second after the first burst.
        for (int second = 0; second < 25; second++)
        {
            for (int i = 0; i < 30; i++)
            {
                Publish(hub, RpcEventId.PayloadRejected, 1);
                time.Advance(TimeSpan.FromMilliseconds(1000.0 / 30));
            }
        }

        long[] counts = Summaries(sink).Select(s => s.Count).ToArray();
        Assert.HasCount(2, counts, string.Join(",", counts));

        // Quiet traffic within the limit: the remaining count is reported once, then nothing more.
        for (int i = 0; i < 30; i++)
        {
            time.Advance(TimeSpan.FromSeconds(1));
            Publish(hub, RpcEventId.PayloadRejected, 1);
        }

        RecordedEvent[] summaries = Summaries(sink);
        Assert.HasCount(3, summaries);
        long delivered = sink.Received.Count(e => e.Id == RpcEventId.PayloadRejected);
        Assert.AreEqual(25 * 30 + 30, delivered + summaries.Sum(s => s.Count), "every event is delivered or counted");
    }

    [TestMethod]
    public void EventsSuppressed_FlushedByAnErrorEvent_AfterTheFloodStops()
    {
        var time = new ManualTimeProvider();
        var sink = new RecordingSink("a");
        RpcEventHub hub = new RpcEventHub.Builder().AddSink(sink).UseTimeProvider(time).Build();

        Publish(hub, RpcEventId.PayloadRejected, 140);
        Publish(hub, RpcEventId.TransportFailed, 1);
        Assert.IsEmpty(Summaries(sink), "not due yet");

        time.Advance(TimeSpan.FromSeconds(10));
        Publish(hub, RpcEventId.TransportFailed, 1);

        Assert.AreEqual(40, Summaries(sink).Single().Count);
    }

    [TestMethod]
    public void WallClockSteppingBack_NeverSilencesAnId()
    {
        var time = new ManualTimeProvider();
        var sink = new RecordingSink("a", [], RpcEventLevel.Trace, RpcEventCategory.Ingest);
        RpcEventHub hub = new RpcEventHub.Builder().AddSink(sink).UseTimeProvider(time).Build();

        Publish(hub, RpcEventId.PayloadRejected, 150);
        time.StepWallClock(TimeSpan.FromHours(-1));
        Publish(hub, RpcEventId.PayloadRejected, 150);

        Assert.HasCount(200, sink.Log, "the step grants one fresh burst instead of an hour of silence");

        time.Advance(TimeSpan.FromSeconds(1));
        Publish(hub, RpcEventId.PayloadRejected, 150);
        Assert.HasCount(300, sink.Log, "the normal rate resumes");
    }

    [TestMethod]
    public void WallClockSteppingBack_DoesNotDelayTheSummary()
    {
        var time = new ManualTimeProvider();
        var sink = new RecordingSink("a");
        RpcEventHub hub = new RpcEventHub.Builder().AddSink(sink).UseTimeProvider(time).Build();

        Publish(hub, RpcEventId.PayloadRejected, 130);
        time.StepWallClock(TimeSpan.FromHours(-1));
        Publish(hub, RpcEventId.TransportFailed, 1);

        Assert.AreEqual(30, Summaries(sink).Single().Count);
    }

    [TestMethod]
    public void WallClockSteppingBack_DoesNotDelayTheNextFaultReport()
    {
        var time = new ManualTimeProvider();
        var observer = new RecordingSink("o");
        RpcEventHub hub = new RpcEventHub.Builder().AddSink(new ThrowingSink()).AddSink(observer).UseTimeProvider(time).Build();

        hub.Emit(EventFactory.Consumer(level: RpcEventLevel.Error));
        time.StepWallClock(TimeSpan.FromHours(-1));
        hub.Emit(EventFactory.Consumer(level: RpcEventLevel.Error));

        Assert.AreEqual(2, observer.Received.Count(e => e.Id == RpcEventId.EventSinkFaulted));
    }

    [TestMethod]
    public void EventsSuppressed_IsNotItselfRateLimited()
    {
        var time = new ManualTimeProvider();
        var sink = new RecordingSink("a");
        RpcEventHub hub = new RpcEventHub.Builder().AddSink(sink).UseTimeProvider(time).SetRateLimit(1).Build();

        // Every catalogue id at Warning or below gets suppressed, so one flush produces many summaries.
        int limitedIds = 0;
        for (int index = 0; index < RpcEventCatalogue.Count; index++)
        {
            var id = new RpcEventId(RpcEventCatalogue.IdAt(index));
            if (RpcEventCatalogue.DefaultLevelAt(index) <= RpcEventLevel.Warning && index < RpcEventCatalogue.EventsSuppressedIndex)
            {
                Publish(hub, id, 3);
                limitedIds++;
            }
        }

        time.Advance(TimeSpan.FromSeconds(10));
        Publish(hub, RpcEventId.PayloadRejected, 1);

        Assert.HasCount(limitedIds, Summaries(sink));
        Assert.IsTrue(Summaries(sink).All(s => s.Count == 2));
    }

    [TestMethod]
    public void EventsSuppressed_NotDelivered_WhenDiagnosticsDisabled()
    {
        var time = new ManualTimeProvider();
        var log = new List<RecordedEvent>();
        var sink = new RecordingSink("a", log, RpcEventLevel.Trace, RpcEventCategory.Ingest);
        RpcEventHub hub = new RpcEventHub.Builder().AddSink(sink).UseTimeProvider(time).Build();

        Publish(hub, RpcEventId.PayloadRejected, 150);
        time.Advance(TimeSpan.FromSeconds(10));
        Publish(hub, RpcEventId.PayloadRejected, 1);

        Assert.IsEmpty(Summaries(sink));
        Assert.AreEqual(101, sink.Received.Count());
    }

    private static void Publish(RpcEventHub hub, RpcEventId id, int count)
    {
        for (int i = 0; i < count; i++)
        {
            hub.PublishLibrary(id);
        }
    }

    private static RecordedEvent[] Summaries(RecordingSink sink) =>
        sink.Received.Where(e => e.Id == RpcEventId.EventsSuppressed).ToArray();
}
