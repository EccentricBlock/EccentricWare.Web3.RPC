using EccentricWare.Web3.RPC.Diagnostics;

namespace EccentricWare.Web3.RPC.Tests.Diagnostics;

// Explicit clock readings stand in for threads whose reading is older than one another thread already used.
[TestClass]
public sealed class RpcEventRateLimiterTests
{
    private static readonly long T = new DateTimeOffset(2026, 11, 25, 12, 0, 0, TimeSpan.Zero).UtcTicks;

    [TestMethod]
    [DataRow(1L)]
    [DataRow(TimeSpan.TicksPerMillisecond)]
    [DataRow(TimeSpan.TicksPerSecond / 2)]
    [DataRow(TimeSpan.TicksPerSecond)]
    public void StaleReadingDuringAFlood_DoesNotRestartTheBucket(long staleBy)
    {
        var limiter = new RpcEventRateLimiter(100, 1, TimeSpan.FromSeconds(10));
        for (int i = 0; i < 100; i++)
        {
            Assert.IsTrue(limiter.TryAcquire(0, T));
        }

        Assert.IsFalse(limiter.TryAcquire(0, T), "bucket empty");
        Assert.IsFalse(limiter.TryAcquire(0, T - staleBy), "a slightly older reading is not a clock step");
        Assert.IsFalse(limiter.TryAcquire(0, T), "the stale reading did not refill the bucket");
    }

    [TestMethod]
    public void RealClockStepBack_RestartsTheBucketOnce()
    {
        var limiter = new RpcEventRateLimiter(100, 1, TimeSpan.FromSeconds(10));
        for (int i = 0; i < 100; i++)
        {
            limiter.TryAcquire(0, T);
        }

        long stepped = T - TimeSpan.TicksPerHour;
        int granted = 0;
        for (int i = 0; i < 300; i++)
        {
            granted += limiter.TryAcquire(0, stepped) ? 1 : 0;
        }

        Assert.AreEqual(100, granted);
    }

    [TestMethod]
    [DataRow(1L)]
    [DataRow(TimeSpan.TicksPerSecond / 2)]
    [DataRow(TimeSpan.TicksPerSecond)]
    public void StaleReading_DoesNotFireTheSummaryEarly(long staleBy)
    {
        var limiter = new RpcEventRateLimiter(100, 1, TimeSpan.FromSeconds(10));
        limiter.RecordSuppressed(0, T);

        Assert.IsFalse(limiter.TryBeginSummary(T - staleBy));
        Assert.IsFalse(limiter.TryBeginSummary(T + TimeSpan.TicksPerSecond * 10 - 1));
        Assert.IsTrue(limiter.TryBeginSummary(T + TimeSpan.TicksPerSecond * 10));
        Assert.IsFalse(limiter.TryBeginSummary(T + TimeSpan.TicksPerSecond * 20), "one summary per schedule");
        Assert.AreEqual(1, limiter.TakeSuppressed(0));
        Assert.AreEqual(0, limiter.TakeSuppressed(0));
    }

    [TestMethod]
    public void RealClockStepBack_FiresTheScheduledSummary()
    {
        var limiter = new RpcEventRateLimiter(100, 1, TimeSpan.FromSeconds(10));
        limiter.RecordSuppressed(0, T);

        Assert.IsTrue(limiter.TryBeginSummary(T - TimeSpan.TicksPerHour));
    }

    [TestMethod]
    public void StaleReading_DoesNotRepeatAFaultReportWithinTheMinute()
    {
        var time = new ManualTimeProvider();
        var observer = new RecordingSink("o");
        RpcEventHub hub = new RpcEventHub.Builder().AddSink(new ThrowingSink()).AddSink(observer).UseTimeProvider(time).Build();

        hub.Emit(EventFactory.Consumer(level: RpcEventLevel.Error));
        time.StepWallClock(TimeSpan.FromMilliseconds(-900));
        hub.Emit(EventFactory.Consumer(level: RpcEventLevel.Error));

        Assert.AreEqual(1, observer.Received.Count(e => e.Id == RpcEventId.EventSinkFaulted));
    }
}
