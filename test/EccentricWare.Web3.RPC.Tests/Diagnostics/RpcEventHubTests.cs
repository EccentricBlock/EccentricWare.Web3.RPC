using EccentricWare.Web3.RPC.Diagnostics;
using EccentricWare.Web3.RPC.Methods;

namespace EccentricWare.Web3.RPC.Tests.Diagnostics;

[TestClass]
public sealed class RpcEventHubTests
{
    private static readonly RpcEventLevel[] AllLevels = Enum.GetValues<RpcEventLevel>();
    private static readonly RpcEventCategory[] AllCategories = Enum.GetValues<RpcEventCategory>();
    private static readonly string[] RegistrationOrder = ["first", "second", "third"];

    // Mask

    [TestMethod]
    public void Disabled_HasNoEnabledLevelOrCategory()
    {
        RpcEventHub hub = RpcEventHub.Disabled;

        foreach (RpcEventLevel level in AllLevels)
        {
            foreach (RpcEventCategory category in AllCategories)
            {
                Assert.IsFalse(hub.IsEnabled(level, category), $"{level}/{category}");
            }
        }

        Assert.IsFalse(hub.IsEnabled(RpcEventId.PayloadRejected, out _));
        Assert.IsFalse(hub.Emit(EventFactory.Consumer()), "a valid event nobody listens to is not delivered (§20 DR7)");
    }

    [TestMethod]
    public void IsEnabled_ReflectsSinkInterestAtBuildTime()
    {
        var sink = new RecordingSink("a", [], RpcEventLevel.Warning, RpcEventCategory.Parse | RpcEventCategory.Consumer);
        RpcEventHub hub = new RpcEventHub.Builder().AddSink(sink).Build();

        Assert.IsTrue(hub.IsEnabled(RpcEventLevel.Warning, RpcEventCategory.Parse));
        Assert.IsTrue(hub.IsEnabled(RpcEventLevel.Critical, RpcEventCategory.Consumer));
        Assert.IsFalse(hub.IsEnabled(RpcEventLevel.Information, RpcEventCategory.Parse));
        Assert.IsFalse(hub.IsEnabled(RpcEventLevel.Error, RpcEventCategory.Ingest));
        Assert.IsFalse(hub.IsEnabled(RpcEventLevel.Error, RpcEventCategory.None));
        Assert.IsTrue(hub.IsEnabled(RpcEventLevel.Error, RpcEventCategory.Ingest | RpcEventCategory.Parse), "any category matches");
        Assert.IsFalse(hub.IsEnabled((RpcEventLevel)6, RpcEventCategory.Parse), "undefined level");
        Assert.IsFalse(hub.IsEnabled((RpcEventLevel)255, RpcEventCategory.Parse), "undefined level");

        Assert.IsTrue(hub.IsEnabled(RpcEventId.SuspiciousInput, out RpcEventLevel level));
        Assert.AreEqual(RpcEventLevel.Warning, level);
        Assert.IsFalse(hub.IsEnabled(RpcEventId.MessageRejected, out _), "Information < Warning");
        Assert.IsFalse(hub.IsEnabled(RpcEventId.PayloadRejected, out _), "Ingest not wanted");
        Assert.IsFalse(hub.IsEnabled(new RpcEventId(60001), out _), "consumer ids are not catalogue ids");
    }

    [TestMethod]
    public void Sink_CanNarrowAtRunTime_ButNotWiden()
    {
        var log = new List<RecordedEvent>();
        var narrowing = new SwitchableSink("narrow", log);
        var widening = new SwitchableSink("widen", log) { Enabled = false };
        RpcEventHub hub = new RpcEventHub.Builder().AddSink(narrowing).AddSink(widening).Build();

        narrowing.Enabled = false;
        widening.Enabled = true;
        hub.Emit(EventFactory.Consumer(level: RpcEventLevel.Error));

        Assert.IsEmpty(narrowing.Received.ToArray(), "narrowing applies on emit");
        Assert.HasCount(1, widening.Received.ToArray(), "the hub mask came from the narrowing sink, so the event reached the recheck");

        RpcEventHub widenOnly = new RpcEventHub.Builder().AddSink(new SwitchableSink("w", log) { Enabled = false }).Build();
        Assert.IsFalse(widenOnly.IsEnabled(RpcEventLevel.Error, RpcEventCategory.Consumer), "widening after build is ignored");
    }

    // Fan-out

    [TestMethod]
    public void Sinks_ReceiveEventsInRegistrationOrder()
    {
        var log = new List<RecordedEvent>();
        RpcEventHub hub = new RpcEventHub.Builder()
            .AddSink(new RecordingSink("first", log))
            .AddSink(new RecordingSink("second", log))
            .AddSink(new RecordingSink("third", log))
            .SetRateLimit(0)
            .Build();

        for (int i = 0; i < 5; i++)
        {
            hub.Emit(EventFactory.Consumer(60000 + i));
        }

        Assert.HasCount(15, log);
        for (int i = 0; i < 5; i++)
        {
            string[] order = log.Skip(i * 3).Take(3).Select(e => e.Sink).ToArray();
            CollectionAssert.AreEqual(RegistrationOrder, order, $"event {i}");
            Assert.IsTrue(log.Skip(i * 3).Take(3).All(e => e.Id.Value == 60000 + i));
        }
    }

    [TestMethod]
    public void Sink_AddedTwice_ReceivesTwice()
    {
        var sink = new RecordingSink("a");
        RpcEventHub hub = new RpcEventHub.Builder().AddSink(sink).AddSink(sink).Build();

        hub.Emit(EventFactory.Consumer());

        Assert.HasCount(2, sink.Received.ToArray());
    }

    // Sink faults

    [TestMethod]
    public void ThrowingSink_IsContained_AndReportedToOtherSinks()
    {
        var time = new ManualTimeProvider();
        var log = new List<RecordedEvent>();
        var before = new RecordingSink("before", log);
        var thrower = new ThrowingSink();
        var after = new RecordingSink("after", log);
        RpcEventHub hub = new RpcEventHub.Builder().AddSink(before).AddSink(thrower).AddSink(after).UseTimeProvider(time).Build();

        Assert.IsTrue(hub.Emit(EventFactory.Consumer(60001) with { ExchangeId = 42 }));

        Assert.AreEqual(1, thrower.Calls, "the faulted sink does not receive its own fault report");
        Assert.AreEqual(1, hub.SinkFaultCount);
        foreach (RecordingSink sink in new[] { before, after })
        {
            RecordedEvent[] received = sink.Received.ToArray();
            Assert.HasCount(2, received, sink.Name);
            Assert.AreEqual(1, received.Count(e => e.Id.Value == 60001));
            RecordedEvent fault = received.Single(e => e.Id == RpcEventId.EventSinkFaulted);
            Assert.AreEqual(RpcEventLevel.Error, fault.Level);
            Assert.AreEqual(RpcEventCategory.Diagnostics, fault.Category);
            Assert.AreSame(thrower.Fault, fault.Exception);
            Assert.AreEqual(new RpcEventId(60001), fault.RelatedId);
            Assert.AreEqual(1, fault.Count);
            Assert.AreEqual(42, fault.ExchangeId);
            Assert.AreEqual(time.GetUtcNow(), fault.Timestamp);
        }

        // The sink after the faulted one still received the original event, after the fault report.
        CollectionAssert.AreEqual(
            new[] { ("before", 60001), ("before", 9002), ("after", 9002), ("after", 60001) },
            log.Select(e => (e.Sink, e.Id.Value)).ToArray());
    }

    [TestMethod]
    public void SinkFaulted_ReportedAtMostOncePerMinute_WithCountOfFaults()
    {
        var time = new ManualTimeProvider();
        var observer = new RecordingSink("observer");
        RpcEventHub hub = new RpcEventHub.Builder()
            .AddSink(new ThrowingSink()).AddSink(observer).UseTimeProvider(time).SetRateLimit(0).Build();

        hub.Emit(EventFactory.Consumer());
        Assert.AreEqual(1, FaultReports(observer).Single().Count);

        for (int i = 0; i < 5; i++)
        {
            time.Advance(TimeSpan.FromSeconds(11));
            hub.Emit(EventFactory.Consumer());
        }

        Assert.HasCount(1, FaultReports(observer), "55 s later: still throttled");

        time.Advance(TimeSpan.FromSeconds(5) - TimeSpan.FromTicks(1));
        hub.Emit(EventFactory.Consumer());
        Assert.HasCount(1, FaultReports(observer), "one tick short of a minute");

        time.Advance(TimeSpan.FromTicks(1));
        hub.Emit(EventFactory.Consumer());
        RecordedEvent[] reports = FaultReports(observer);
        Assert.HasCount(2, reports, "a minute after the first report");
        Assert.AreEqual(7, reports[1].Count, "faults while throttled are counted into the next report");
        Assert.AreEqual(8, hub.SinkFaultCount);
        Assert.AreEqual(8, observer.Received.Count(e => e.Id.Value == 60001), "the observer never misses an event");
    }

    [TestMethod]
    public void SinkFaulted_ThrottledPerSink()
    {
        var observer = new RecordingSink("observer");
        var first = new ThrowingSink();
        var second = new ThrowingSink();
        RpcEventHub hub = new RpcEventHub.Builder()
            .AddSink(first).AddSink(second).AddSink(observer).UseTimeProvider(new ManualTimeProvider()).Build();

        hub.Emit(EventFactory.Consumer());
        hub.Emit(EventFactory.Consumer());

        RecordedEvent[] reports = FaultReports(observer);
        Assert.HasCount(2, reports, "one report per sink, then both throttled");
        CollectionAssert.AreEquivalent(new Exception[] { first.Fault, second.Fault }, reports.Select(r => r.Exception).ToArray());
    }

    [TestMethod]
    public void SinkFault_DuringFaultReport_IsCountedButNotReported()
    {
        // Two throwers: each fault report goes to the other thrower, which faults again. That second fault must not recurse.
        var a = new ThrowingSink();
        var b = new ThrowingSink();
        RpcEventHub hub = new RpcEventHub.Builder().AddSink(a).AddSink(b).UseTimeProvider(new ManualTimeProvider()).Build();

        hub.Emit(EventFactory.Consumer());

        // a: original; b: a's report, original, (b's report goes to a) → a: 2 calls, b: 2 calls.
        Assert.AreEqual(2, a.Calls);
        Assert.AreEqual(2, b.Calls);
        Assert.AreEqual(4, hub.SinkFaultCount);
    }

    [TestMethod]
    public void SinkThrowingFromIsEnabled_IsContained()
    {
        var filter = new ThrowingFilterSink();
        var observer = new RecordingSink("observer");
        RpcEventHub hub = new RpcEventHub.Builder().AddSink(filter).AddSink(observer).UseTimeProvider(new ManualTimeProvider()).Build();
        filter.Armed = true;

        hub.Emit(EventFactory.Consumer());

        Assert.AreEqual(1, hub.SinkFaultCount);
        Assert.AreEqual(1, observer.Received.Count(e => e.Id == RpcEventId.EventSinkFaulted));
        Assert.AreEqual(1, observer.Received.Count(e => e.Id.Value == 60001));
    }

    [TestMethod]
    public void SinkThrowingFromIsEnabledAtBuild_IsTreatedAsInterested()
    {
        var filter = new ThrowingFilterSink { Armed = true };
        var observer = new RecordingSink("observer", [], RpcEventLevel.Critical, RpcEventCategory.Diagnostics);

        RpcEventHub hub = new RpcEventHub.Builder().AddSink(filter).AddSink(observer).UseTimeProvider(new ManualTimeProvider()).Build();
        hub.Emit(EventFactory.Consumer());

        Assert.IsTrue(hub.IsEnabled(RpcEventLevel.Trace, RpcEventCategory.Consumer));
        Assert.AreEqual(1, hub.SinkFaultCount, "the fault surfaces on delivery");
    }

    [TestMethod]
    public void SinkFaulted_NotDelivered_WhenDiagnosticsDisabled()
    {
        var observer = new RecordingSink("observer", [], RpcEventLevel.Trace, RpcEventCategory.Consumer);
        RpcEventHub hub = new RpcEventHub.Builder().AddSink(new ThrowingSink()).AddSink(observer).Build();

        hub.Emit(EventFactory.Consumer());

        Assert.AreEqual(1, hub.SinkFaultCount);
        Assert.IsFalse(observer.Received.Any(e => e.Id == RpcEventId.EventSinkFaulted));
    }

    // Consumer events

    [TestMethod]
    [DataRow(int.MinValue)]
    [DataRow(-1)]
    [DataRow(0)]
    [DataRow(1001)]
    [DataRow(9002)]
    [DataRow(59999)]
    public void Emit_RejectsIdsBelow60000(int id)
    {
        var sink = new RecordingSink("a");
        RpcEventHub hub = new RpcEventHub.Builder().AddSink(sink).Build();

        Assert.IsFalse(hub.Emit(EventFactory.Consumer(id)));
        Assert.IsEmpty(sink.Log);
    }

    [TestMethod]
    [DataRow(60000)]
    [DataRow(65535)]
    [DataRow(int.MaxValue)]
    public void Emit_AcceptsIdsFrom60000(int id)
    {
        var sink = new RecordingSink("a");
        RpcEventHub hub = new RpcEventHub.Builder().AddSink(sink).Build();

        Assert.IsTrue(hub.Emit(EventFactory.Consumer(id)));
        Assert.AreEqual(id, sink.Log.Single().Id.Value);
    }

    [TestMethod]
    public void Emit_RejectsEveryCategoryOtherThanConsumer()
    {
        var sink = new RecordingSink("a");
        RpcEventHub hub = new RpcEventHub.Builder().AddSink(sink).Build();

        RpcEventCategory[] wrong = [.. AllCategories.Where(c => c != RpcEventCategory.Consumer),
            RpcEventCategory.Consumer | RpcEventCategory.Parse, (RpcEventCategory)ushort.MaxValue];
        foreach (RpcEventCategory category in wrong)
        {
            Assert.IsFalse(hub.Emit(new RpcEvent(new RpcEventId(60001), RpcEventLevel.Error, category)), category.ToString());
        }

        Assert.IsEmpty(sink.Log);
    }

    [TestMethod]
    public void Emit_RejectsUndefinedLevels()
    {
        var sink = new RecordingSink("a");
        RpcEventHub hub = new RpcEventHub.Builder().AddSink(sink).Build();

        Assert.IsFalse(hub.Emit(EventFactory.Consumer(level: (RpcEventLevel)6)));
        Assert.IsFalse(hub.Emit(EventFactory.Consumer(level: (RpcEventLevel)255)));
        Assert.IsEmpty(sink.Log);
    }

    [TestMethod]
    public void Emit_DefaultEvent_IsRejectedWithoutThrowing()
    {
        RpcEventHub hub = new RpcEventHub.Builder().AddSink(new RecordingSink("a")).Build();

        Assert.IsFalse(hub.Emit(default));
    }

    // Level overrides

    [TestMethod]
    public void SetLevel_RaisesAnEventIntoAWarningSink()
    {
        var sink = new RecordingSink("a", [], RpcEventLevel.Warning);
        RpcEventHub plain = new RpcEventHub.Builder().AddSink(sink).Build();
        RpcEventHub raised = new RpcEventHub.Builder().AddSink(sink).SetLevel(RpcEventId.PayloadParsed, RpcEventLevel.Warning).Build();

        plain.PublishLibrary(RpcEventId.PayloadParsed);
        Assert.IsEmpty(sink.Log, "Debug by default");

        raised.PublishLibrary(RpcEventId.PayloadParsed);
        Assert.AreEqual(RpcEventLevel.Warning, sink.Log.Single().Level);
        Assert.AreEqual(RpcEventLevel.Warning, raised.GetLevel(RpcEventId.PayloadParsed));
        Assert.AreEqual(RpcEventLevel.Debug, plain.GetLevel(RpcEventId.PayloadParsed));
    }

    [TestMethod]
    public void SetLevel_LowersAnEventOutOfAnInformationSink()
    {
        var sink = new RecordingSink("a", [], RpcEventLevel.Information);
        RpcEventHub hub = new RpcEventHub.Builder().AddSink(sink).SetLevel(RpcEventId.PayloadRejected, RpcEventLevel.Trace).Build();

        Assert.IsFalse(hub.IsEnabled(RpcEventId.PayloadRejected, out _));
        Assert.IsTrue(hub.IsEnabled(RpcEventId.IngestTimeout, out _), "other ids keep their levels");
        hub.PublishLibrary(RpcEventId.PayloadRejected);
        Assert.IsEmpty(sink.Log);
    }

    [TestMethod]
    public void SetLevel_LastCallWins_AndAppliesToDiagnosticsEvents()
    {
        var observer = new RecordingSink("o");
        RpcEventHub hub = new RpcEventHub.Builder()
            .AddSink(new ThrowingSink()).AddSink(observer)
            .SetLevel(RpcEventId.EventSinkFaulted, RpcEventLevel.Debug)
            .SetLevel(RpcEventId.EventSinkFaulted, RpcEventLevel.Critical)
            .Build();

        hub.Emit(EventFactory.Consumer());

        Assert.AreEqual(RpcEventLevel.Critical, observer.Received.Single(e => e.Id == RpcEventId.EventSinkFaulted).Level);
    }

    [TestMethod]
    public void Builder_RejectsInvalidArguments()
    {
        var builder = new RpcEventHub.Builder();

        Assert.ThrowsExactly<ArgumentNullException>(() => builder.AddSink(null!));
        Assert.ThrowsExactly<ArgumentNullException>(() => builder.UseTimeProvider(null!));
        Assert.ThrowsExactly<ArgumentOutOfRangeException>(() => builder.SetRateLimit(-1));
        Assert.ThrowsExactly<ArgumentOutOfRangeException>(() => builder.SetLevel(new RpcEventId(60001), RpcEventLevel.Error));
        Assert.ThrowsExactly<ArgumentOutOfRangeException>(() => builder.SetLevel(new RpcEventId(1007), RpcEventLevel.Error));
        Assert.ThrowsExactly<ArgumentOutOfRangeException>(() => builder.SetLevel(RpcEventId.PayloadRejected, (RpcEventLevel)6));
    }

    [TestMethod]
    public void Builder_ChangesAfterBuild_DoNotAffectTheHub()
    {
        var builder = new RpcEventHub.Builder().IncludeUnlistedMethodNames(true).SetRateLimit(5);
        RpcEventHub hub = builder.Build();

        builder.AddSink(new RecordingSink("late")).IncludeUnlistedMethodNames(false).SetRateLimit(7)
            .SetLevel(RpcEventId.PayloadRejected, RpcEventLevel.Critical);

        Assert.IsFalse(hub.IsEnabled(RpcEventLevel.Critical, RpcEventCategory.Consumer));
        Assert.IsTrue(hub.IncludeUnlistedMethodNames);
        Assert.AreEqual(5, hub.RateLimit);
        Assert.AreEqual(RpcEventLevel.Warning, hub.GetLevel(RpcEventId.PayloadRejected));
    }

    [TestMethod]
    public void Builder_Defaults()
    {
        RpcEventHub hub = new RpcEventHub.Builder().Build();

        Assert.AreEqual(100, hub.RateLimit);
        Assert.IsFalse(hub.IncludeUnlistedMethodNames);
        Assert.IsNull(hub.GetLevel(new RpcEventId(60001)));
    }

    // Exchange ids

    [TestMethod]
    public void NextExchangeId_IsUniqueAndMonotonicAcross16Threads()
    {
        const int Threads = 16;
        const int PerThread = 20_000;
        long[][] seen = new long[Threads][];
        long floor = RpcEventHub.NextExchangeId();
        ConcurrentRun.OnThreads(Threads, t =>
        {
            long[] ids = new long[PerThread];
            for (int i = 0; i < PerThread; i++)
            {
                ids[i] = RpcEventHub.NextExchangeId();
            }

            seen[t] = ids;
        });
        long ceiling = RpcEventHub.NextExchangeId();

        foreach (long[] ids in seen)
        {
            for (int i = 1; i < ids.Length; i++)
            {
                Assert.IsGreaterThan(ids[i - 1], ids[i], "strictly increasing within a thread");
            }
        }

        long[] all = seen.SelectMany(ids => ids).ToArray();
        Assert.HasCount(Threads * PerThread, all.Distinct().ToArray(), "no id handed out twice");
        Assert.IsTrue(all.All(id => id > floor && id < ceiling), "every id falls between calls made before and after");
        Assert.IsGreaterThan(0, floor);
    }

    // Timestamps, method names and excerpts

    [TestMethod]
    public void Timestamp_FilledFromTimeProvider_WhenDefault_AndKeptOtherwise()
    {
        var time = new ManualTimeProvider();
        var sink = new RecordingSink("a");
        RpcEventHub hub = new RpcEventHub.Builder().AddSink(sink).UseTimeProvider(time).Build();
        var explicitTime = new DateTimeOffset(2000, 1, 1, 0, 0, 0, TimeSpan.Zero);

        hub.Emit(EventFactory.Consumer());
        time.Advance(TimeSpan.FromSeconds(3));
        hub.Emit(EventFactory.Consumer() with { Timestamp = explicitTime });

        Assert.AreEqual(time.GetUtcNow() - TimeSpan.FromSeconds(3), sink.Log[0].Timestamp);
        Assert.AreEqual(explicitTime, sink.Log[1].Timestamp);
    }

    [TestMethod]
    public void UnlistedMethodName_IsEmpty_ByDefault()
    {
        var sink = new RecordingSink("a");
        RpcEventHub hub = new RpcEventHub.Builder().AddSink(sink).Build();

        hub.Emit(EventFactory.Consumer() with { MethodName = "eth_secretSauce"u8 });
        if (hub.IsEnabled(RpcEventId.UnlistedMethod, out RpcEventLevel level))
        {
            hub.Publish(new RpcEvent(RpcEventId.UnlistedMethod, level, RpcEventCategory.Classification) { MethodName = "eth_x"u8 });
        }

        Assert.HasCount(2, sink.Log);
        Assert.IsTrue(sink.Log.All(e => e.MethodName.Length == 0));
    }

    [TestMethod]
    public void RegisteredMethodName_IsDeliveredUnchanged()
    {
        var sink = new RecordingSink("a");
        RpcEventHub hub = new RpcEventHub.Builder().AddSink(sink).Build();
        byte[] name = "eth_call\n\"x\""u8.ToArray();

        hub.Emit(EventFactory.Consumer() with { MethodId = new RpcMethodId(7), MethodName = name });

        CollectionAssert.AreEqual(name, sink.Log.Single().MethodName);
    }

    [TestMethod]
    public void UnlistedMethodName_IsEscapedAndTruncated_WhenEnabled()
    {
        var sink = new RecordingSink("a");
        RpcEventHub hub = new RpcEventHub.Builder().AddSink(sink).IncludeUnlistedMethodNames(true).Build();

        hub.Emit(EventFactory.Consumer() with { MethodName = "a\"b\\c\nd"u8 });
        hub.Emit(EventFactory.Consumer() with { MethodName = Enumerable.Repeat((byte)'x', 200).ToArray() });

        Assert.AreEqual("a\\\"b\\\\c\\u000ad", System.Text.Encoding.UTF8.GetString(sink.Log[0].MethodName));
        Assert.HasCount(64, sink.Log[1].MethodName);
    }

    [TestMethod]
    public void Excerpt_IsAlwaysCleared()
    {
        var sink = new RecordingSink("a");
        RpcEventHub hub = new RpcEventHub.Builder().AddSink(sink).Build();

        hub.Emit(EventFactory.Consumer() with { Excerpt = "{\"secret\":1}"u8 });

        Assert.IsEmpty(sink.Log.Single().Excerpt);
    }

    private static RecordedEvent[] FaultReports(RecordingSink sink) =>
        sink.Received.Where(e => e.Id == RpcEventId.EventSinkFaulted).ToArray();
}
