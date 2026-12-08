using EccentricWare.Web3.RPC.Diagnostics;

namespace EccentricWare.Web3.RPC.Tests.Diagnostics;

/// <summary>
/// <see cref="RpcEventHub.Emit"/> returns <see langword="true"/> only when the event was delivered: a sink's
/// <see cref="IRpcEventSink.OnEvent"/> took it and returned. Every way of not delivering it returns
/// <see langword="false"/> (§13.3, §20 DR7).
/// </summary>
[TestClass]
public sealed class RpcEventEmitResultTests
{
    [TestMethod]
    public void DeliveredToASink_ReturnsTrue()
    {
        var sink = new RecordingSink("a");
        RpcEventHub hub = new RpcEventHub.Builder().AddSink(sink).Build();

        Assert.IsTrue(hub.Emit(EventFactory.Consumer()));
        Assert.HasCount(1, sink.Log);
    }

    [TestMethod]
    public void NoSinks_ReturnsFalse()
    {
        Assert.IsFalse(RpcEventHub.Disabled.Emit(EventFactory.Consumer(level: RpcEventLevel.Critical)));
        Assert.IsFalse(new RpcEventHub.Builder().Build().Emit(EventFactory.Consumer()));
    }

    [TestMethod]
    [DataRow(RpcEventLevel.Trace)]
    [DataRow(RpcEventLevel.Debug)]
    [DataRow(RpcEventLevel.Information)]
    [DataRow(RpcEventLevel.Warning)]
    public void BelowEverySinksLevel_ReturnsFalse(RpcEventLevel level)
    {
        var sink = new RecordingSink("a", [], RpcEventLevel.Error);
        RpcEventHub hub = new RpcEventHub.Builder().AddSink(sink).Build();

        Assert.IsFalse(hub.Emit(EventFactory.Consumer(level: level)));
        Assert.IsTrue(hub.Emit(EventFactory.Consumer(level: RpcEventLevel.Error)), "the same hub delivers an Error");
        Assert.HasCount(1, sink.Log);
    }

    [TestMethod]
    public void NoSinkWantsTheConsumerCategory_ReturnsFalse()
    {
        var sink = new RecordingSink("a", [], RpcEventLevel.Trace, RpcEventCategory.Parse);
        RpcEventHub hub = new RpcEventHub.Builder().AddSink(sink).Build();

        Assert.IsFalse(hub.Emit(EventFactory.Consumer(level: RpcEventLevel.Critical)));
        Assert.IsEmpty(sink.Log);
    }

    [TestMethod]
    public void EverySinkDeclinesAtDelivery_ReturnsFalse()
    {
        var log = new List<RecordedEvent>();
        var first = new SwitchableSink("first", log);
        var second = new SwitchableSink("second", log);
        RpcEventHub hub = new RpcEventHub.Builder().AddSink(first).AddSink(second).Build();
        first.Enabled = false;
        second.Enabled = false;

        Assert.IsFalse(hub.Emit(EventFactory.Consumer()), "interested when built, not when the event arrives");

        second.Enabled = true;
        Assert.IsTrue(hub.Emit(EventFactory.Consumer()), "one sink is enough");
        Assert.AreEqual("second", log.Single().Sink);
    }

    [TestMethod]
    public void RateLimited_ReturnsFalse()
    {
        var time = new ManualTimeProvider();
        var sink = new RecordingSink("a");
        RpcEventHub hub = new RpcEventHub.Builder().AddSink(sink).SetRateLimit(2).UseTimeProvider(time).Build();

        Assert.IsTrue(hub.Emit(EventFactory.Consumer(60001)));
        Assert.IsTrue(hub.Emit(EventFactory.Consumer(60002)));
        Assert.IsFalse(hub.Emit(EventFactory.Consumer(60003)), "consumer events share one bucket, now empty");
        Assert.IsTrue(hub.Emit(EventFactory.Consumer(60004, RpcEventLevel.Error)), "Error and above are not rate-limited");
        Assert.HasCount(3, sink.Log);

        time.Advance(TimeSpan.FromSeconds(1));
        Assert.IsTrue(hub.Emit(EventFactory.Consumer(60005)), "the bucket refills");
    }

    [TestMethod]
    public void OnlySinkThrows_ReturnsFalse()
    {
        var thrower = new ThrowingSink();
        RpcEventHub hub = new RpcEventHub.Builder().AddSink(thrower).Build();

        Assert.IsFalse(hub.Emit(EventFactory.Consumer()));
        Assert.AreEqual(1, thrower.Calls);
        Assert.AreEqual(1, hub.SinkFaultCount);
    }

    [TestMethod]
    public void OneSinkThrowsAndAnotherReceives_ReturnsTrue()
    {
        var observer = new RecordingSink("o");
        RpcEventHub hub = new RpcEventHub.Builder().AddSink(new ThrowingSink()).AddSink(observer).Build();

        Assert.IsTrue(hub.Emit(EventFactory.Consumer()));
        Assert.ContainsSingle(observer.Log.Where(e => e.Id.Value == 60001), "the observer received the event (after the fault report)");
    }

    [TestMethod]
    public void SinkFilterThrows_ReturnsFalse()
    {
        var filter = new ThrowingFilterSink();
        RpcEventHub hub = new RpcEventHub.Builder().AddSink(filter).Build();
        filter.Armed = true;

        Assert.IsFalse(hub.Emit(EventFactory.Consumer()));
        Assert.AreEqual(1, hub.SinkFaultCount);
    }

    [TestMethod]
    [DataRow(RpcEventHub.DefaultRateLimit)]
    [DataRow(0)]
    public void SanitisedDelivery_ReturnsTrue(int rateLimit)
    {
        // An unlisted method name and no timestamp send the event down the sanitising path (§13.5).
        var sink = new RecordingSink("a");
        RpcEventHub hub = new RpcEventHub.Builder().AddSink(sink).SetRateLimit(rateLimit).Build();

        Assert.IsTrue(hub.Emit(EventFactory.Consumer() with { MethodName = "eth_secret"u8 }));
        Assert.IsEmpty(sink.Log.Single().MethodName);
    }

    [TestMethod]
    public void NestedEmitPastTheDepthLimit_ReturnsFalse()
    {
        var nested = new NestingSink();
        RpcEventHub hub = new RpcEventHub.Builder().AddSink(nested).SetRateLimit(0).Build();
        nested.Hub = hub;

        Assert.IsTrue(hub.Emit(EventFactory.Consumer(60001)));
        Assert.HasCount(2, nested.Results);
        Assert.IsTrue(nested.Results[0], "depth 1 is delivered");
        Assert.IsFalse(nested.Results[1], "depth 2 is dropped");
    }

    // Emits once from each delivery and records what Emit returned.
    private sealed class NestingSink : IRpcEventSink
    {
        public RpcEventHub? Hub { get; set; }

        public List<bool> Results { get; } = [];

        public bool IsEnabled(RpcEventLevel level, RpcEventCategory category) => true;

        public void OnEvent(in RpcEvent e)
        {
            if (Hub is not null && Results.Count < 2)
            {
                // Reserve the slot first: the nested emit re-enters before this call returns.
                int slot = Results.Count;
                Results.Add(false);
                Results[slot] = Hub.Emit(EventFactory.Consumer(e.Id.Value + 1));
            }
        }
    }
}
