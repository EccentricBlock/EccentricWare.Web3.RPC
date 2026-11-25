using EccentricWare.Web3.RPC.Buffers;

namespace EccentricWare.Web3.RPC.Tests.Buffers;

[TestClass]
public sealed class LargeBufferPoolTests
{
    private const int MiB = 1 << 20;

    [TestMethod]
    public void Return_FifthSameClassReturn_IsDropped()
    {
        RpcBufferPool pool = new(poisonReturnedBuffers: false);
        byte[][] originals = RentMany(pool, 5, 2 * MiB);

        foreach (byte[] array in originals)
        {
            pool.Return(array, 0);
        }

        Assert.AreEqual(4, pool.LargePool.RetainedCount(2 * MiB));
        Assert.AreEqual(0, pool.OutstandingBytes);

        byte[][] again = RentMany(pool, 5, 2 * MiB);
        for (int i = 0; i < 4; i++)
        {
            Assert.AreSame(originals[i], again[i], $"Rent {i} should reuse return {i}.");
        }

        Assert.IsFalse(originals.Any(o => ReferenceEquals(o, again[4])), "The fifth return was dropped, so the fifth rent allocates.");
        Assert.AreEqual(10 * MiB, pool.OutstandingBytes);
        ReturnAll(pool, again);
    }

    [TestMethod]
    public void Return_DefaultCap_Retains32MiBButNot64MiB()
    {
        RpcBufferPool pool = new(poisonReturnedBuffers: false);

        byte[][] atCap = RentMany(pool, 1, 32 * MiB);
        byte[][] aboveCap = RentMany(pool, 1, 64 * MiB);
        Assert.AreEqual(96L * MiB, pool.OutstandingBytes, "A rent above the cap is still served and charged.");
        ReturnAll(pool, atCap);
        ReturnAll(pool, aboveCap);

        Assert.AreEqual(1, pool.LargePool.RetainedCount(32 * MiB));
        Assert.AreEqual(0, pool.LargePool.RetainedCount(64 * MiB));
        Assert.AreEqual(0, pool.OutstandingBytes);
        byte[][] again = RentMany(pool, 1, 64 * MiB);
        Assert.AreNotSame(aboveCap[0], again[0]);
        ReturnAll(pool, again);
    }

    [TestMethod]
    [DataRow(4L << 20, 4 << 20, 8 << 20)]
    [DataRow(3L << 20, 2 << 20, 4 << 20)]
    [DataRow(2L << 20, 2 << 20, 4 << 20)]
    public void Return_Cap_RetainsAtOrBelowAndDropsAbove(long cap, int retained, int dropped)
    {
        RpcBufferPool pool = new(poisonReturnedBuffers: false, maxRetainedBufferBytes: cap);

        // A below-cap 2 MiB array, unless the at-cap class is itself 2 MiB.
        byte[][] below = retained == 2 * MiB ? [] : RentMany(pool, 1, 2 * MiB);
        byte[][] kept = RentMany(pool, 1, retained);
        byte[][] above = RentMany(pool, 1, dropped);
        ReturnAll(pool, below);
        ReturnAll(pool, kept);
        ReturnAll(pool, above);

        Assert.AreEqual(1, pool.LargePool.RetainedCount(2 * MiB));
        Assert.AreEqual(1, pool.LargePool.RetainedCount(retained));
        Assert.AreEqual(0, pool.LargePool.RetainedCount(dropped));
        Assert.AreSame(kept[0], RentMany(pool, 1, retained)[0]);
        Assert.AreNotSame(above[0], RentMany(pool, 1, dropped)[0]);
    }

    [TestMethod]
    public void Return_ClassesRetainIndependently()
    {
        RpcBufferPool pool = new(poisonReturnedBuffers: false);
        ReturnAll(pool, RentMany(pool, 4, 2 * MiB));
        ReturnAll(pool, RentMany(pool, 1, 4 * MiB));

        Assert.AreEqual(4, pool.LargePool.RetainedCount(2 * MiB));
        Assert.AreEqual(1, pool.LargePool.RetainedCount(4 * MiB));
        Assert.AreEqual(0, pool.LargePool.RetainedCount(8 * MiB));
    }

    [TestMethod]
    public void Return_RetentionZero_KeepsNothing()
    {
        RpcBufferPool pool = new(poisonReturnedBuffers: false, largeBufferRetention: 0);
        byte[][] first = RentMany(pool, 1, 2 * MiB);
        ReturnAll(pool, first);

        Assert.AreEqual(0, pool.LargePool.RetainedCount(2 * MiB));
        byte[][] second = RentMany(pool, 1, 2 * MiB);
        Assert.AreNotSame(first[0], second[0]);
        ReturnAll(pool, second);
        Assert.AreEqual(0, pool.OutstandingBytes);
    }

    [TestMethod]
    public void Return_RetentionOne_SecondReturnDropsAndRentsDoNotHang()
    {
        RpcBufferPool pool = new(poisonReturnedBuffers: false, largeBufferRetention: 1);
        Task run = Task.Run(() =>
        {
            byte[][] first = RentMany(pool, 2, 2 * MiB);
            ReturnAll(pool, first);
            Assert.AreEqual(1, pool.LargePool.RetainedCount(2 * MiB));

            byte[][] second = RentMany(pool, 2, 2 * MiB);
            Assert.AreSame(first[0], second[0]);
            Assert.AreNotSame(first[1], second[1]);
            ReturnAll(pool, second);
        });

        Assert.IsTrue(run.Wait(TimeSpan.FromSeconds(10)), "The large pool hung.");
        Assert.AreEqual(0, pool.OutstandingBytes);
    }

    [TestMethod]
    [DataRow(0, false)]
    [DataRow(-1, false)]
    [DataRow(1 << 20, false)]
    [DataRow(2 << 20, true)]
    [DataRow(3 << 20, false)]
    [DataRow(1 << 30, true)]
    [DataRow(int.MinValue, false)]
    [DataRow(int.MaxValue, false)]
    public void IsSizeClass_AcceptsPowersOfTwoFrom2MiBTo1GiB(int length, bool expected)
    {
        Assert.AreEqual(expected, LargeBufferPool.IsSizeClass(length));
    }

    [TestMethod]
    [DataRow(1 << 20)]
    [DataRow(3 << 20)]
    public void Rent_NonClassLength_Throws(int length)
    {
        // Internal contract: RpcBufferPool rounds to a class before calling.
        LargeBufferPool pool = new(4);

        Assert.ThrowsExactly<ArgumentOutOfRangeException>(() => pool.Rent(length));
    }

    [TestMethod]
    public void Return_NonClassArray_IsDropped()
    {
        LargeBufferPool pool = new(4);

        pool.Return(new byte[3 * MiB]);
        pool.Return(new byte[MiB]);

        Assert.AreEqual(0, pool.RetainedCount(2 * MiB));
        Assert.AreEqual(0, pool.RetainedCount(4 * MiB));
    }

    private static byte[][] RentMany(RpcBufferPool pool, int count, int length)
    {
        byte[][] arrays = new byte[count][];
        for (int i = 0; i < count; i++)
        {
            Assert.IsTrue(pool.TryRent(length, out byte[]? array));
            Assert.HasCount(length, array);
            arrays[i] = array;
        }

        return arrays;
    }

    private static void ReturnAll(RpcBufferPool pool, byte[][] arrays)
    {
        foreach (byte[] array in arrays)
        {
            pool.Return(array, 0);
        }
    }
}
