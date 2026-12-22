using EccentricWare.Web3.RPC.Buffers;

namespace EccentricWare.Web3.RPC.Tests.Buffers;

[TestClass]
public sealed class BoundedObjectPoolTests
{
    [TestMethod]
    public void TryRent_EmptyPool_ReturnsFalse()
    {
        BoundedObjectPool<object> pool = new(4);

        Assert.IsFalse(pool.TryRent(out object? item));
        Assert.IsNull(item);
        Assert.AreEqual(0, pool.Count);
        for (int i = 0; i < 5; i++)
        {
            pool.Return(new object());
        }

        Assert.AreEqual(4, pool.Count, "it keeps at most its capacity");
    }

    [TestMethod]
    public void Return_ThenTryRent_YieldsSameObjectsLastInFirstOut()
    {
        // One stripe: the order is last in, first out within a stripe.
        BoundedObjectPool<object> pool = new(4, null, maxStripes: 1);
        object a = new();
        object b = new();

        pool.Return(a);
        pool.Return(b);

        Assert.AreEqual(2, pool.Count);
        Assert.IsTrue(pool.TryRent(out object? first));
        Assert.IsTrue(pool.TryRent(out object? second));
        Assert.AreSame(b, first);
        Assert.AreSame(a, second);
        Assert.IsFalse(pool.TryRent(out _));
    }

    [TestMethod]
    public void Return_FullPool_DropsAndInvokesCallbackForEachExtra()
    {
        List<object> dropped = [];
        BoundedObjectPool<object> pool = new(3, dropped.Add, maxStripes: 1);
        object[] items = [new(), new(), new(), new(), new()];

        foreach (object item in items)
        {
            pool.Return(item);
        }

        Assert.AreEqual(3, pool.Count);
        Assert.HasCount(2, dropped);
        Assert.AreSame(items[3], dropped[0]);
        Assert.AreSame(items[4], dropped[1]);
        for (int i = 2; i >= 0; i--)
        {
            Assert.IsTrue(pool.TryRent(out object? rented));
            Assert.AreSame(items[i], rented);
        }
    }

    [TestMethod]
    public void Return_FullPoolWithoutCallback_Drops()
    {
        BoundedObjectPool<object> pool = new(1);

        pool.Return(new object());
        pool.Return(new object());

        Assert.AreEqual(1, pool.Count);
    }

    [TestMethod]
    public void Return_AfterRentFreesSlot_IsRetained()
    {
        int drops = 0;
        BoundedObjectPool<object> pool = new(2, _ => drops++);
        pool.Return(new object());
        pool.Return(new object());

        Assert.IsTrue(pool.TryRent(out object? item));
        pool.Return(item);

        Assert.AreEqual(0, drops);
        Assert.AreEqual(2, pool.Count);
    }

    [TestMethod]
    public void CapacityZero_RentsNothingAndDropsEverything()
    {
        int drops = 0;
        BoundedObjectPool<object> pool = new(0, _ => drops++);

        pool.Return(new object());

        Assert.AreEqual(1, drops);
        Assert.IsFalse(pool.TryRent(out _));
        Assert.AreEqual(0, pool.Count);
    }

    [TestMethod]
    public void ManyLaps_KeepLifoOrderAndCapacity()
    {
        int drops = 0;
        BoundedObjectPool<object> pool = new(3, _ => drops++, maxStripes: 1);

        for (int lap = 0; lap < 50; lap++)
        {
            object[] items = [new(), new(), new(), new()];
            foreach (object item in items)
            {
                pool.Return(item);
            }

            for (int i = 2; i >= 0; i--)
            {
                Assert.IsTrue(pool.TryRent(out object? rented));
                Assert.AreSame(items[i], rented);
            }

            Assert.IsFalse(pool.TryRent(out _));
        }

        Assert.AreEqual(50, drops);
    }

    [TestMethod]
    public void CapacityOne_SecondReturnDropsAndRentsDoNotHang()
    {
        // Regression (from the former ring): a one-slot Vyukov ring could not tell full from free, so it overwrote the
        // first object and the next TryRent spun for ever.
        List<object> dropped = [];
        BoundedObjectPool<object> pool = new(1, dropped.Add);
        object a = new();
        object b = new();

        Task run = Task.Run(() =>
        {
            pool.Return(a);
            pool.Return(b);
            Assert.AreEqual(1, pool.Count);
            Assert.IsTrue(pool.TryRent(out object? first));
            Assert.AreSame(a, first);
            Assert.IsFalse(pool.TryRent(out _));
            pool.Return(b);
            Assert.IsTrue(pool.TryRent(out object? second));
            Assert.AreSame(b, second);
        });

        Assert.IsTrue(run.Wait(TimeSpan.FromSeconds(10)), "The pool hung.");
        Assert.HasCount(1, dropped);
        Assert.AreSame(b, dropped[0]);
    }

    [TestMethod]
    public void CapacityTwo_ManyLapsKeepBound()
    {
        int drops = 0;
        BoundedObjectPool<object> pool = new(2, _ => drops++, maxStripes: 1);

        for (int lap = 0; lap < 20; lap++)
        {
            object[] items = [new(), new(), new()];
            foreach (object item in items)
            {
                pool.Return(item);
            }

            Assert.AreEqual(2, pool.Count);
            Assert.IsTrue(pool.TryRent(out object? x));
            Assert.IsTrue(pool.TryRent(out object? y));
            Assert.AreSame(items[1], x);
            Assert.AreSame(items[0], y);
            Assert.IsFalse(pool.TryRent(out _));
        }

        Assert.AreEqual(20, drops);
    }

    [TestMethod]
    public void Constructor_NegativeCapacity_Throws()
    {
        Assert.ThrowsExactly<ArgumentOutOfRangeException>(() => new BoundedObjectPool<object>(-1));
    }

    [TestMethod]
    public void Return_Null_Throws()
    {
        BoundedObjectPool<object> pool = new(1);

        Assert.ThrowsExactly<ArgumentNullException>(() => pool.Return(null!));
        Assert.AreEqual(0, pool.Count);
    }
}
