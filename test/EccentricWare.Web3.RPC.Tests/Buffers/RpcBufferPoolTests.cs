using EccentricWare.Web3.RPC.Buffers;

namespace EccentricWare.Web3.RPC.Tests.Buffers;

[TestClass]
public sealed class RpcBufferPoolTests
{
    private const int MiB = 1 << 20;

    [TestMethod]
    public void Constructor_Defaults_MatchSpec()
    {
        RpcBufferPool pool = new();

        Assert.AreEqual(long.MaxValue, pool.MaxOutstandingBytes);
        Assert.AreEqual(0, pool.OutstandingBytes);
        Assert.IsTrue(pool.ClearOnReturn);
        Assert.AreEqual(4, pool.LargeBufferRetention);
        Assert.AreEqual(32L * MiB, pool.MaxRetainedBufferBytes);
        Assert.AreEqual(4 * Environment.ProcessorCount, pool.EnvelopeStateCapacity);
    }

    [TestMethod]
    public void Shared_IsOneUnlimitedInstanceWithDefaults()
    {
        Assert.AreSame(RpcBufferPool.Shared, RpcBufferPool.Shared);
        Assert.AreEqual(long.MaxValue, RpcBufferPool.Shared.MaxOutstandingBytes);
        Assert.IsTrue(RpcBufferPool.Shared.ClearOnReturn);
        Assert.AreEqual(4, RpcBufferPool.Shared.LargeBufferRetention);
        Assert.AreEqual(32L * MiB, RpcBufferPool.Shared.MaxRetainedBufferBytes);
        Assert.AreEqual(4 * Environment.ProcessorCount, RpcBufferPool.Shared.EnvelopeStateCapacity);
    }

    [TestMethod]
    public void Constructor_StoresEveryOption()
    {
        RpcBufferPool pool = new(maxOutstandingBytes: 1234, largeBufferRetention: 0, clearOnReturn: false, envelopeStateCapacity: 1000);

        Assert.AreEqual(1234, pool.MaxOutstandingBytes);
        Assert.AreEqual(0, pool.LargeBufferRetention);
        Assert.IsFalse(pool.ClearOnReturn);
        Assert.AreEqual(1000, pool.EnvelopeStateCapacity);
    }

    [TestMethod]
    [DataRow(0L)]
    [DataRow(-1L)]
    [DataRow(long.MinValue)]
    public void Constructor_NonPositiveBudget_Throws(long budget)
    {
        ArgumentOutOfRangeException exception = Assert.ThrowsExactly<ArgumentOutOfRangeException>(() => new RpcBufferPool(maxOutstandingBytes: budget));
        Assert.AreEqual("maxOutstandingBytes", exception.ParamName);
    }

    [TestMethod]
    [DataRow(-1)]
    [DataRow(1025)]
    [DataRow(int.MaxValue)]
    public void Constructor_RetentionOutOfRange_Throws(int retention)
    {
        ArgumentOutOfRangeException exception = Assert.ThrowsExactly<ArgumentOutOfRangeException>(() => new RpcBufferPool(largeBufferRetention: retention));
        Assert.AreEqual("largeBufferRetention", exception.ParamName);
    }

    [TestMethod]
    [DataRow(0)]
    [DataRow(1024)]
    public void Constructor_RetentionAtBounds_IsAccepted(int retention)
    {
        Assert.AreEqual(retention, new RpcBufferPool(largeBufferRetention: retention).LargeBufferRetention);
    }

    [TestMethod]
    [DataRow(long.MinValue)]
    [DataRow(0L)]
    [DataRow((2L << 20) - 1)]
    [DataRow((1L << 30) + 1)]
    [DataRow(long.MaxValue)]
    public void Constructor_MaxRetainedBufferBytesOutOfRange_Throws(long bytes)
    {
        ArgumentOutOfRangeException exception = Assert.ThrowsExactly<ArgumentOutOfRangeException>(() => new RpcBufferPool(maxRetainedBufferBytes: bytes));
        Assert.AreEqual("maxRetainedBufferBytes", exception.ParamName);
    }

    [TestMethod]
    [DataRow(2L << 20)]
    [DataRow(3L << 20)]
    [DataRow(1L << 30)]
    public void Constructor_MaxRetainedBufferBytesInRange_IsAccepted(long bytes)
    {
        Assert.AreEqual(bytes, new RpcBufferPool(maxRetainedBufferBytes: bytes).MaxRetainedBufferBytes);
    }

    [TestMethod]
    [DataRow(0)]
    [DataRow(-1)]
    [DataRow((1 << 20) + 1)]
    public void Constructor_EnvelopeStateCapacityOutOfRange_Throws(int capacity)
    {
        ArgumentOutOfRangeException exception = Assert.ThrowsExactly<ArgumentOutOfRangeException>(() => new RpcBufferPool(envelopeStateCapacity: capacity));
        Assert.AreEqual("envelopeStateCapacity", exception.ParamName);
    }

    [TestMethod]
    [DataRow(1)]
    [DataRow(1 << 20)]
    public void Constructor_EnvelopeStateCapacityAtBounds_IsAccepted(int capacity)
    {
        Assert.AreEqual(capacity, new RpcBufferPool(envelopeStateCapacity: capacity).EnvelopeStateCapacity);
    }

    [TestMethod]
    public void TryRent_5000_Charges8192()
    {
        RpcBufferPool pool = new(poisonReturnedBuffers: false);

        Assert.IsTrue(pool.TryRent(5000, out byte[]? array));

        Assert.HasCount(8192, array);
        Assert.AreEqual(8192, pool.OutstandingBytes);
        pool.Return(array, 5000);
        Assert.AreEqual(0, pool.OutstandingBytes);
    }

    [TestMethod]
    [DataRow(1, 16)]
    [DataRow(16, 16)]
    [DataRow(17, 32)]
    [DataRow(8192, 8192)]
    [DataRow(8193, 16384)]
    [DataRow(1 << 20, 1 << 20)]
    [DataRow((1 << 20) + 1, 2 << 20)]
    [DataRow((4 << 20) - 1, 4 << 20)]
    [DataRow((4 << 20) + 1, 8 << 20)]
    public void TryRent_ChargesArrayLengthNotRequest(int requested, int expectedLength)
    {
        RpcBufferPool pool = new(poisonReturnedBuffers: false);

        Assert.IsTrue(pool.TryRent(requested, out byte[]? array));

        Assert.HasCount(expectedLength, array);
        Assert.AreEqual(expectedLength, pool.OutstandingBytes);
        pool.Return(array, requested);
        Assert.AreEqual(0, pool.OutstandingBytes);
    }

    [TestMethod]
    [DataRow(4)]
    [DataRow(32)]
    public void TryRent_ExactPowerOfTwoLimit_ReturnsExactlyThatLength(int mebibytes)
    {
        // F30: Rent(limit) must not round up the way Rent(limit + 1) does.
        RpcBufferPool pool = new(poisonReturnedBuffers: false);

        Assert.IsTrue(pool.TryRent(mebibytes * MiB, out byte[]? array));

        Assert.HasCount(mebibytes * MiB, array);
        Assert.AreEqual(mebibytes * MiB, pool.OutstandingBytes);
        pool.Return(array, 0);
    }

    [TestMethod]
    public void TryRent_LargeRequest_BypassesSmallPool()
    {
        RecordingArrayPool<byte> small = new();
        RpcBufferPool pool = new(poisonReturnedBuffers: false, smallPool: small);

        Assert.IsTrue(pool.TryRent(MiB + 1, out byte[]? large));
        Assert.IsTrue(pool.TryRent(MiB, out byte[]? smallest));
        pool.Return(large, 0);
        pool.Return(smallest, 0);

        Assert.AreEqual(1, small.RentCount);
        Assert.HasCount(1, small.Returns);
        Assert.AreSame(smallest, small.Returns[0].Array);
        Assert.IsTrue(pool.TryRent(2 * MiB, out byte[]? reused));
        Assert.AreSame(large, reused, "the large pool kept it");
        pool.Return(reused, 0);
    }

    [TestMethod]
    public void TryRent_Zero_ReturnsEmptyArrayAndChargesNothing()
    {
        RecordingArrayPool<byte> small = new();
        RpcBufferPool pool = new(poisonReturnedBuffers: false, smallPool: small);

        Assert.IsTrue(pool.TryRent(0, out byte[]? array));

        Assert.IsEmpty(array);
        Assert.AreEqual(0, pool.OutstandingBytes);
        pool.Return(array, 0);
        Assert.AreEqual(0, pool.OutstandingBytes);
        Assert.AreEqual(0, small.RentCount);
        Assert.IsEmpty(small.Returns);
    }

    [TestMethod]
    [DataRow(-1)]
    [DataRow(int.MinValue)]
    [DataRow((1 << 30) + 1)]
    [DataRow(int.MaxValue)]
    public void TryRent_InvalidLength_RefusesWithoutThrowingOrCharging(int length)
    {
        RpcBufferPool pool = new(poisonReturnedBuffers: false);
        Assert.IsTrue(pool.TryRent(100, out byte[]? held));

        Assert.IsFalse(pool.TryRent(length, out byte[]? array));

        Assert.IsNull(array);
        Assert.AreEqual(128, pool.OutstandingBytes);
        pool.Return(held, 100);
    }

    [TestMethod]
    public void TryRent_OverBudget_RefusesAndLeavesOutstandingUnchanged()
    {
        RpcBufferPool pool = new(poisonReturnedBuffers: false, maxOutstandingBytes: 10_000);

        Assert.IsTrue(pool.TryRent(5000, out byte[]? first));
        Assert.AreEqual(8192, pool.OutstandingBytes);

        Assert.IsFalse(pool.TryRent(5000, out byte[]? refused));
        Assert.IsNull(refused);
        Assert.AreEqual(8192, pool.OutstandingBytes);

        Assert.IsTrue(pool.TryRent(1000, out byte[]? second));
        Assert.AreEqual(9216, pool.OutstandingBytes);
        Assert.IsFalse(pool.TryRent(1000, out _));
        Assert.AreEqual(9216, pool.OutstandingBytes);

        pool.Return(first, 5000);
        pool.Return(second, 1000);
        Assert.AreEqual(0, pool.OutstandingBytes);

        Assert.IsTrue(pool.TryRent(5000, out byte[]? again));
        pool.Return(again, 0);
    }

    [TestMethod]
    [DataRow(8192L, true)]
    [DataRow(8191L, false)]
    public void TryRent_BudgetBoundary_ComparesArrayLength(long budget, bool expected)
    {
        RpcBufferPool pool = new(poisonReturnedBuffers: false, maxOutstandingBytes: budget);

        Assert.AreEqual(expected, pool.TryRent(5000, out byte[]? array));

        Assert.AreEqual(expected ? 8192 : 0, pool.OutstandingBytes);
        pool.Return(array, 0);
    }

    [TestMethod]
    public void TryRent_LargeOverBudget_RefusesWithoutAllocating()
    {
        RpcBufferPool pool = new(poisonReturnedBuffers: false, maxOutstandingBytes: 3 * MiB);

        Assert.IsFalse(pool.TryRent((2 * MiB) + 1, out _));
        Assert.AreEqual(0, pool.OutstandingBytes);

        Assert.IsTrue(pool.TryRent(2 * MiB, out byte[]? array));
        Assert.AreEqual(2 * MiB, pool.OutstandingBytes);
        pool.Return(array, 0);
    }

    [TestMethod]
    public void Return_ZeroesUsedRegionOnly()
    {
        RecordingArrayPool<byte> small = new();
        RpcBufferPool pool = new(poisonReturnedBuffers: false, smallPool: small);
        Assert.IsTrue(pool.TryRent(100, out byte[]? array));
        array.AsSpan().Fill(0xAA);

        pool.Return(array, 100);

        byte[] snapshot = small.Returns.Single().Snapshot;
        Assert.HasCount(128, snapshot);
        BufferAssert.All(snapshot.AsSpan(0, 100), (byte)0, "The used region must be zeroed.");
        BufferAssert.All(snapshot.AsSpan(100), (byte)0xAA, "Bytes past the used region are left alone.");
    }

    [TestMethod]
    [DataRow(-1)]
    [DataRow(129)]
    [DataRow(int.MinValue)]
    [DataRow(int.MaxValue)]
    public void Return_UsedLengthOutOfRange_ZeroesWholeArray(int usedLength)
    {
        RecordingArrayPool<byte> small = new();
        RpcBufferPool pool = new(poisonReturnedBuffers: false, smallPool: small);
        Assert.IsTrue(pool.TryRent(100, out byte[]? array));
        array.AsSpan().Fill(0xAA);

        pool.Return(array, usedLength);

        BufferAssert.All(small.Returns.Single().Snapshot.AsSpan(), (byte)0);
        Assert.AreEqual(0, pool.OutstandingBytes);
    }

    [TestMethod]
    public void Return_ClearOnReturnOff_LeavesBytes()
    {
        RecordingArrayPool<byte> small = new();
        RpcBufferPool pool = new(poisonReturnedBuffers: false, smallPool: small, clearOnReturn: false);
        Assert.IsTrue(pool.TryRent(100, out byte[]? array));
        array.AsSpan().Fill(0xAA);

        pool.Return(array, 100);

        BufferAssert.All(small.Returns.Single().Snapshot.AsSpan(), (byte)0xAA);
    }

    [TestMethod]
    [DataRow(true)]
    [DataRow(false)]
    public void Return_PoisonOn_FillsWholeArrayWith0xDB(bool clearOnReturn)
    {
        RecordingArrayPool<byte> small = new();
        RpcBufferPool pool = new(poisonReturnedBuffers: true, smallPool: small, clearOnReturn: clearOnReturn);
        Assert.IsTrue(pool.TryRent(100, out byte[]? array));
        array.AsSpan().Fill(0xAA);

        pool.Return(array, 10);

        BufferAssert.All(small.Returns.Single().Snapshot.AsSpan(), (byte)0xDB);
    }

    [TestMethod]
    public void Return_LargeBuffer_ZeroesUsedRegionBeforeRetention()
    {
        RpcBufferPool pool = new(poisonReturnedBuffers: false);
        Assert.IsTrue(pool.TryRent(2 * MiB, out byte[]? array));
        array.AsSpan(0, 1000).Fill(0xAA);
        array[^1] = 0xAA;

        pool.Return(array, 1000);

        // Only this test uses this pool, so the retained array is safe to inspect.
        Assert.AreEqual(0, pool.OutstandingBytes);
        Assert.IsTrue(pool.TryRent(2 * MiB, out byte[]? retained));
        Assert.AreSame(array, retained, "the large pool kept it");
        BufferAssert.All(retained.AsSpan(0, 1000), (byte)0);
        Assert.AreEqual(0xAA, retained[^1]);
        pool.Return(retained, 0);
    }

    [TestMethod]
    public void Return_LargeBufferWithPoisonOn_FillsWholeArray()
    {
        RpcBufferPool pool = new(poisonReturnedBuffers: true);
        Assert.IsTrue(pool.TryRent(2 * MiB, out byte[]? array));
        array.AsSpan(0, 10).Fill(0xAA);

        pool.Return(array, 10);

        BufferAssert.All(array.AsSpan(), RpcBufferPool.PoisonByte);
    }

    [TestMethod]
    public void Return_NullOrEmpty_IsIgnored()
    {
        RpcBufferPool pool = new(poisonReturnedBuffers: true);

        pool.Return(null, 10);
        pool.Return([], 10);

        Assert.AreEqual(0, pool.OutstandingBytes);
    }

    [TestMethod]
    public void TryRent_SuppliedPool_ServesAndReceivesSmallBuffers()
    {
        RecordingArrayPool<byte> small = new();
        RpcBufferPool pool = new(poisonReturnedBuffers: false, smallPool: small);

        Assert.IsTrue(pool.TryRent(300, out byte[]? array));
        pool.Return(array, 300);

        Assert.AreEqual(1, small.RentCount);
        Assert.AreEqual(1, small.ReturnCountFor(array));
    }

    [TestMethod]
    public void TryRent_SuppliedPoolReturnsShortArray_RefusesAndHandsItBack()
    {
        RecordingArrayPool<byte> small = new(n => n - 1);
        RpcBufferPool pool = new(poisonReturnedBuffers: false, smallPool: small);

        Assert.IsFalse(pool.TryRent(300, out byte[]? array));

        Assert.IsNull(array);
        Assert.AreEqual(0, pool.OutstandingBytes);
        Assert.HasCount(1, small.Returns);
    }

    [TestMethod]
    public void TryRent_SuppliedPoolReturnsLargerArray_ChargesItsLength()
    {
        RecordingArrayPool<byte> small = new(_ => 65536);
        RpcBufferPool pool = new(poisonReturnedBuffers: false, smallPool: small);

        Assert.IsTrue(pool.TryRent(5000, out byte[]? array));

        Assert.AreEqual(65536, pool.OutstandingBytes);
        pool.Return(array, 5000);
        Assert.AreEqual(0, pool.OutstandingBytes);
    }

    [TestMethod]
    public void TryRent_SuppliedPoolReturnsSmallerThanPredicted_ChargesItsLength()
    {
        RecordingArrayPool<byte> small = new(n => n);
        RpcBufferPool pool = new(poisonReturnedBuffers: false, smallPool: small);

        Assert.IsTrue(pool.TryRent(5000, out byte[]? array));

        Assert.AreEqual(5000, pool.OutstandingBytes);
        pool.Return(array, 5000);
        Assert.AreEqual(0, pool.OutstandingBytes);
    }

    [TestMethod]
    public void TryRent_SuppliedPoolOvershootsBudget_RefusesAndHandsItBack()
    {
        RecordingArrayPool<byte> small = new(_ => 65536);
        RpcBufferPool pool = new(poisonReturnedBuffers: false, smallPool: small, maxOutstandingBytes: 10_000);

        Assert.IsFalse(pool.TryRent(5000, out byte[]? array));

        Assert.IsNull(array);
        Assert.AreEqual(0, pool.OutstandingBytes);
        Assert.HasCount(1, small.Returns);
    }

    [TestMethod]
    public void TryRent_SuppliedPoolThrows_PropagatesAndReleasesReservation()
    {
        RecordingArrayPool<byte> small = new() { RentFailure = new InvalidOperationException("pool fault") };
        RpcBufferPool pool = new(poisonReturnedBuffers: false, smallPool: small, maxOutstandingBytes: 10_000);

        Assert.ThrowsExactly<InvalidOperationException>(() => pool.TryRent(5000, out _));

        Assert.AreEqual(0, pool.OutstandingBytes);
    }
}
