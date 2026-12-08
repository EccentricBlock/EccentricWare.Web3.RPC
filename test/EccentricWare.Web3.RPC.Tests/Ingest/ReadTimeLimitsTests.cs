using EccentricWare.Web3.RPC.Ingest;

namespace EccentricWare.Web3.RPC.Tests.Ingest;

/// <summary>The breach arithmetic of a stream read (§5.6, §20 DR18), with the defaults: 30 s, 4 KiB/s after 2 s.</summary>
[TestClass]
public sealed class ReadTimeLimitsTests
{
    private const long Second = TimeSpan.TicksPerSecond;

    [TestMethod]
    public void BreachTicks_IsTheGracePeriod_TheAverageRate_OrTheDuration()
    {
        ReadTimeLimits limits = Configured(RpcIngestOptions.Default);

        Assert.AreEqual(2 * Second, limits.BreachTicks(0), "no bytes: the grace period");
        Assert.AreEqual(2 * Second, limits.BreachTicks(4096), "1 s of data still breaches at the grace period");
        Assert.AreEqual((10 * Second) + 1, limits.BreachTicks(10 * 4096), "10 s of data at the minimum rate");
        Assert.AreEqual(30 * Second, limits.BreachTicks(long.MaxValue), "never past MaxReadDuration");
        Assert.IsTrue(limits.DurationExceeded(30 * Second));
        Assert.IsFalse(limits.DurationExceeded((30 * Second) - 1));
    }

    [TestMethod]
    public void WindowBreachTicks_FirstWindowClosesAtTheGracePeriod_AndEachStepMovesIt()
    {
        ReadTimeLimits limits = Configured(RpcIngestOptions.Default);

        Assert.AreEqual(2 * Second, limits.WindowBreachTicks(), "an empty first window breaches as it closes");

        // 8 KiB is exactly the 4 KiB/s minimum over 2 s, so the first window holds; the next one starts empty.
        limits.RecordRate(elapsed: 0, count: 8192);
        Assert.AreEqual(2 * Second + ReadTimeLimits.RateBucketTicks, limits.WindowBreachTicks());

        limits.ResetWindow();
        Assert.AreEqual(2 * Second, limits.WindowBreachTicks(), "a reset window is empty again");
    }

    [TestMethod]
    public void NoMinimumRate_LeavesOnlyTheDuration()
    {
        ReadTimeLimits limits = Configured(RpcIngestOptions.Default with { MinDataRateBytesPerSecond = 0 });

        Assert.AreEqual(30 * Second, limits.BreachTicks(0));
        Assert.AreEqual(long.MaxValue, limits.WindowBreachTicks());
    }

    private static ReadTimeLimits Configured(RpcIngestOptions ingest)
    {
        ReadTimeLimits limits = new();
        limits.Configure(ingest);
        return limits;
    }
}
