using System.Diagnostics;
using EccentricWare.Web3.RPC.Diagnostics;
using EccentricWare.Web3.RPC.Parsing;
using EccentricWare.Web3.RPC.Tests.Parser;

namespace EccentricWare.Web3.RPC.Tests.Diagnostics;

/// <summary>§13.2: an event's <c>TraceId</c> is the current activity's when there is one, at no cost when there is none.</summary>
[TestClass]
[DoNotParallelize]
public sealed class RpcEventTraceIdTests
{
    [TestMethod]
    public void ParseEvents_CarryTheCurrentActivitysTraceId()
    {
        var sink = new ParseEventSink();
        RpcParser parser = ParserKit.Parser(events: ParseEventSink.Hub(sink));
        using Activity activity = new Activity("trace-test").SetIdFormat(ActivityIdFormat.W3C).Start();

        using (ParserKit.Parse(parser, TestPayloads.Utf8("""[{"jsonrpc":"2.0","id":1,"method":"a"},1]""")))
        {
        }

        Assert.IsNotEmpty(sink.Events);
        Assert.IsTrue(sink.Events.All(e => e.TraceId == activity.TraceId), "every event, library and per message");
    }

    [TestMethod]
    public void WithoutAnActivity_TheTraceIdStaysDefault()
    {
        Assert.IsNull(Activity.Current);
        var sink = new ParseEventSink();
        RpcParser parser = ParserKit.Parser(events: ParseEventSink.Hub(sink));
        using (ParserKit.Parse(parser, TestPayloads.Utf8("""{"jsonrpc":"2.0","id":1,"method":"a"}""")))
        {
        }

        Assert.IsTrue(sink.Events.All(e => e.TraceId == default));
    }

    [TestMethod]
    public void AnEmittersOwnTraceId_IsKept()
    {
        var sink = new TraceSink();
        RpcEventHub hub = new RpcEventHub.Builder().AddSink(sink).SetRateLimit(0).Build();
        ActivityTraceId own = ActivityTraceId.CreateRandom();
        using Activity activity = new Activity("other").SetIdFormat(ActivityIdFormat.W3C).Start();

        hub.Emit(EventFactory.Consumer() with { TraceId = own });
        hub.Emit(EventFactory.Consumer());

        Assert.AreEqual(own, sink.Seen[0]);
        Assert.AreEqual(activity.TraceId, sink.Seen[1]);
    }

    [TestMethod]
    [TestCategory(Allocations.Category)]
    public void Stamping_AllocatesNothing_WithOrWithoutAnActivity()
    {
        RpcEventHub hub = new RpcEventHub.Builder().AddSink(new CountingSink()).SetRateLimit(0).Build();
        AssertNoAllocation(() => hub.Emit(EventFactory.Consumer()));

        using Activity activity = new Activity("alloc").SetIdFormat(ActivityIdFormat.W3C).Start();
        AssertNoAllocation(() => hub.Emit(EventFactory.Consumer()));
    }

    private static void AssertNoAllocation(Action emit)
    {
        emit();
        long allocated = Allocations.OnThisThread(() =>
        {
            for (int i = 0; i < 1_000; i++)
            {
                emit();
            }
        });

        Allocations.Check(() => Assert.AreEqual(0, allocated));
    }

    private sealed class TraceSink : IRpcEventSink
    {
        public List<ActivityTraceId> Seen { get; } = [];

        public bool IsEnabled(RpcEventLevel level, RpcEventCategory category) => true;

        public void OnEvent(in RpcEvent e) => Seen.Add(e.TraceId);
    }
}
