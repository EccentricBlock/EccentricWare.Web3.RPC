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
    public void ThrowingSink_FaultPathAfterFirstThrow_AllocatesOnlyTheRuntimeExceptionCost()
    {
        // Throwing is the consumer's allocation (stack trace capture); this guards the hub's own path being bounded.
        var time = new ManualTimeProvider();
        RpcEventHub hub = new RpcEventHub.Builder().AddSink(new ThrowingSink()).AddSink(new CountingSink()).UseTimeProvider(time).Build();
        hub.Emit(EventFactory.Consumer(level: RpcEventLevel.Error));

        long before = GC.GetAllocatedBytesForCurrentThread();
        hub.Emit(EventFactory.Consumer(level: RpcEventLevel.Error));
        long perFault = GC.GetAllocatedBytesForCurrentThread() - before;

        Assert.IsLessThan(4096, perFault, "one rethrown exception's stack trace, nothing per sink or per event");
        Assert.AreEqual(2, hub.SinkFaultCount);
    }

    [TestMethod]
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

        long before = GC.GetAllocatedBytesForCurrentThread();
        for (int i = 0; i < Iterations; i++)
        {
            _ = e.FormatMessage(buffer);
            _ = e.FormatMessage(buffer.AsSpan(0, 40));
        }

        Assert.AreEqual(0, GC.GetAllocatedBytesForCurrentThread() - before);
    }

    private static void AssertNoAllocation(Action body)
    {
        body();
        long before = GC.GetAllocatedBytesForCurrentThread();
        body();
        Assert.AreEqual(0, GC.GetAllocatedBytesForCurrentThread() - before);
    }
}
