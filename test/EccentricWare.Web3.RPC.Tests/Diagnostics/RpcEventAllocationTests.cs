using System.Diagnostics;
using EccentricWare.Web3.RPC.Diagnostics;

namespace EccentricWare.Web3.RPC.Tests.Diagnostics;

// §5.7 rows "Events with no enabled sink" and "Events delivered to synchronous sinks": 0 bytes from the library.
// Every path here runs synchronously on the test thread, so the per-thread counter sees all of its allocations.
[TestClass]
[DoNotParallelize]
public sealed class RpcEventAllocationTests
{
    private const int Iterations = 10_000;

    [TestMethod]
    [TestCategory(Allocations.Category)]
    public void DisabledHub_IsEnabledAndEmit_AllocateNothing()
    {
        RpcEventHub hub = RpcEventHub.Disabled;

        AssertNoAllocation(() =>
        {
            for (int i = 0; i < Iterations; i++)
            {
                _ = hub.IsEnabled(RpcEventLevel.Warning, RpcEventCategory.Consumer);
                _ = hub.IsEnabled(RpcEventId.PayloadRejected, out _);
                hub.Emit(EventFactory.Consumer());
            }
        });
    }

    [TestMethod]
    [TestCategory(Allocations.Category)]
    public void NoOpSink_DeliveredEmit_AllocatesNothing()
    {
        var sink = new CountingSink();
        RpcEventHub hub = new RpcEventHub.Builder().AddSink(sink).SetRateLimit(0).Build();

        AssertNoAllocation(() =>
        {
            for (int i = 0; i < Iterations; i++)
            {
                hub.Emit(EventFactory.Consumer() with { ExchangeId = i });
            }
        });
        Assert.IsGreaterThanOrEqualTo(Iterations, sink.Count);
    }

    [TestMethod]
    [TestCategory(Allocations.Category)]
    public void NoOpSink_RateLimitedAndSuppressedEmits_AllocateNothing()
    {
        var time = new ManualTimeProvider();
        var sink = new CountingSink();
        RpcEventHub hub = new RpcEventHub.Builder().AddSink(sink).UseTimeProvider(time).Build();

        // Includes suppression, the 10 s summaries and refills.
        AssertNoAllocation(() =>
        {
            for (int i = 0; i < Iterations; i++)
            {
                hub.PublishLibrary(RpcEventId.PayloadRejected, exchangeId: i);
                hub.Emit(EventFactory.Consumer(level: RpcEventLevel.Information));
                time.Advance(TimeSpan.FromMilliseconds(3));
            }
        });
        Assert.IsGreaterThan(0, sink.Count);
    }

    [TestMethod]
    [TestCategory(Allocations.Category)]
    public void NoOpSink_UnlistedNameEscaping_AllocatesNothing()
    {
        RpcEventHub hub = new RpcEventHub.Builder().AddSink(new CountingSink()).IncludeUnlistedMethodNames(true).SetRateLimit(0).Build();

        AssertNoAllocation(() =>
        {
            for (int i = 0; i < Iterations; i++)
            {
                hub.Emit(EventFactory.Consumer() with { MethodName = "eth_\n\u202Eunlisted_method_name_that_is_far_longer_than_sixty_four_bytes"u8 });
            }
        });
    }

    [TestMethod]
    [TestCategory(Allocations.Category)]
    public void ThrowingSink_FaultPathAfterFirstThrow_AllocatesOnlyTheRuntimeExceptionCost()
    {
        // Throwing is the consumer's allocation (stack trace capture); this guards the hub's own path being bounded.
        var time = new ManualTimeProvider();
        RpcEventHub hub = new RpcEventHub.Builder().AddSink(new ThrowingSink()).AddSink(new CountingSink()).UseTimeProvider(time).Build();
        hub.Emit(EventFactory.Consumer(level: RpcEventLevel.Error));

        // One window, not retried: a second emit would add a fault to the count asserted below.
        long perFault;
        using (GcFreeWindow window = GcFreeWindow.Open())
        {
            long before = GC.GetAllocatedBytesForCurrentThread();
            hub.Emit(EventFactory.Consumer(level: RpcEventLevel.Error));
            perFault = GC.GetAllocatedBytesForCurrentThread() - before;
            window.AssertHeld("one fault");
        }

        Allocations.Check(() => Assert.IsLessThan(4096, perFault, "one rethrown exception's stack trace, nothing per sink or per event"));
        Assert.AreEqual(2, hub.SinkFaultCount);
    }

    [TestMethod]
    [TestCategory(Allocations.Category)]
    public void FormatMessage_AllocatesNothing()
    {
        var e = new RpcEvent(RpcEventId.PayloadParsed, RpcEventLevel.Debug, RpcEventCategory.Parse)
        {
            ExchangeId = 42,
            MessageIndex = 1,
            MethodName = "eth_call"u8,
            Status = 3,
            StatusKind = RpcStatusKind.Message,
            ErrorCode = -32600,
            Bytes = 400,
            Count = 2,
            RelatedId = RpcEventId.PayloadRejected,
            Duration = TimeSpan.FromMicroseconds(321),
            Flags = RpcMessageFlags.Notification,
            TraceId = ActivityTraceId.CreateRandom(),
            Exception = new InvalidOperationException(),
        };
        char[] buffer = new char[512];
        Assert.IsGreaterThan(100, e.FormatMessage(buffer));

        // A manual window: the event is a ref struct, which a lambda cannot capture.
        long allocated;
        using (GcFreeWindow window = GcFreeWindow.Open())
        {
            long before = GC.GetAllocatedBytesForCurrentThread();
            for (int i = 0; i < Iterations; i++)
            {
                _ = e.FormatMessage(buffer);
                _ = e.FormatMessage(buffer.AsSpan(0, 40));
            }

            allocated = GC.GetAllocatedBytesForCurrentThread() - before;
            window.AssertHeld("FormatMessage");
        }

        Allocations.Check(() => Assert.AreEqual(0, allocated));
    }

    private static void AssertNoAllocation(Action body)
    {
        body();
        long allocated = Allocations.OnThisThread(body);
        Allocations.Check(() => Assert.AreEqual(0, allocated));
    }
}
