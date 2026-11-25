using EccentricWare.Web3.RPC.Ingest;

namespace EccentricWare.Web3.RPC.Tests.Options;

[TestClass]
public sealed class RpcIngestOptionsTests
{
    private static readonly TimeSpan LongestTimer = TimeSpan.FromMilliseconds(4_294_967_294);

    [TestMethod]
    public void Default_MatchesSpec()
    {
        // §5.6 L456-463: 16 KiB initial, 64 KiB trusted, 30 s read, 4 KiB/s after a 2 s grace period.
        RpcIngestOptions options = RpcIngestOptions.Default;

        Assert.AreEqual(16 * 1024, options.InitialBufferBytes);
        Assert.AreEqual(64 * 1024, options.TrustDeclaredLengthUpTo);
        Assert.AreEqual(TimeSpan.FromSeconds(30), options.MaxReadDuration);
        Assert.AreEqual(4 * 1024, options.MinDataRateBytesPerSecond);
        Assert.AreEqual(TimeSpan.FromSeconds(2), options.DataRateGracePeriod);
        Assert.IsTrue(options.IsValid);
        Assert.AreEqual(RpcIngestOptions.Default, new RpcIngestOptions());
    }

    [TestMethod]
    public void BufferSizes_MustBePositive()
    {
        Assert.IsTrue((RpcIngestOptions.Default with { InitialBufferBytes = 1, TrustDeclaredLengthUpTo = 1 }).IsValid);
        Assert.IsFalse((RpcIngestOptions.Default with { InitialBufferBytes = 0 }).IsValid);
        Assert.IsFalse((RpcIngestOptions.Default with { InitialBufferBytes = int.MinValue }).IsValid);
        Assert.IsFalse((RpcIngestOptions.Default with { TrustDeclaredLengthUpTo = 0 }).IsValid);
    }

    [TestMethod]
    public void MaxReadDuration_MustBePositive_AndArmable()
    {
        Assert.IsTrue((RpcIngestOptions.Default with { MaxReadDuration = TimeSpan.FromTicks(1) }).IsValid);
        Assert.IsTrue((RpcIngestOptions.Default with { MaxReadDuration = LongestTimer }).IsValid);
        Assert.IsFalse((RpcIngestOptions.Default with { MaxReadDuration = LongestTimer + TimeSpan.FromTicks(1) }).IsValid);
        Assert.IsFalse((RpcIngestOptions.Default with { MaxReadDuration = TimeSpan.Zero }).IsValid);
        Assert.IsFalse((RpcIngestOptions.Default with { MaxReadDuration = Timeout.InfiniteTimeSpan }).IsValid);
        Assert.IsFalse((RpcIngestOptions.Default with { MaxReadDuration = TimeSpan.MaxValue }).IsValid);
    }

    [TestMethod]
    public void LongestTimer_IsArmableByTheSystemClock()
    {
        // The bound must be one the reader can actually arm.
        using ITimer timer = TimeProvider.System.CreateTimer(_ => { }, null, LongestTimer, Timeout.InfiniteTimeSpan);
        Assert.ThrowsExactly<ArgumentOutOfRangeException>(
            () => TimeProvider.System.CreateTimer(_ => { }, null, LongestTimer + TimeSpan.FromMilliseconds(1), Timeout.InfiniteTimeSpan));
    }

    [TestMethod]
    public void DataRate_ZeroTurnsCheckOff_NegativeIsInvalid()
    {
        Assert.IsTrue((RpcIngestOptions.Default with { MinDataRateBytesPerSecond = 0 }).IsValid);
        Assert.IsFalse((RpcIngestOptions.Default with { MinDataRateBytesPerSecond = -1 }).IsValid);
    }

    [TestMethod]
    public void GracePeriod_FromZeroToLongestTimer()
    {
        Assert.IsTrue((RpcIngestOptions.Default with { DataRateGracePeriod = TimeSpan.Zero }).IsValid);
        Assert.IsTrue((RpcIngestOptions.Default with { DataRateGracePeriod = LongestTimer }).IsValid);
        Assert.IsFalse((RpcIngestOptions.Default with { DataRateGracePeriod = TimeSpan.FromTicks(-1) }).IsValid);
        Assert.IsFalse((RpcIngestOptions.Default with { DataRateGracePeriod = LongestTimer + TimeSpan.FromTicks(1) }).IsValid);
    }

    [TestMethod]
    public void Validate_ReportsEveryFailure_WithPaths()
    {
        RpcIngestOptions broken = new()
        {
            InitialBufferBytes = 0,
            TrustDeclaredLengthUpTo = -5,
            MaxReadDuration = TimeSpan.Zero,
            MinDataRateBytesPerSecond = -1,
            DataRateGracePeriod = TimeSpan.FromSeconds(-1),
        };
        List<string> errors = [];

        Assert.IsFalse(broken.Validate(errors, "Ingest"));
        Assert.HasCount(5, errors);
        foreach (string name in new[] { "InitialBufferBytes", "TrustDeclaredLengthUpTo", "MaxReadDuration", "MinDataRateBytesPerSecond", "DataRateGracePeriod" })
        {
            Assert.IsTrue(errors.Any(e => e.StartsWith($"Ingest.{name} ", StringComparison.Ordinal)), name);
        }
    }
}
