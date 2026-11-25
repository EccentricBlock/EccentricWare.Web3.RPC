using EccentricWare.Web3.RPC.Buffers;

namespace EccentricWare.Web3.RPC.Tests.Buffers;

[TestClass]
public sealed class PooledListTests
{
    private static readonly int[] UnclearedSnapshot = [42, 43, 0, 0];

    [TestMethod]
    public void New_IsEmptyAndRentsNothing()
    {
        RecordingArrayPool<int> arrays = new(n => n);
        using PooledList<int> list = new(arrays);

        Assert.AreEqual(0, list.Count);
        Assert.AreEqual(0, list.Capacity);
        Assert.IsTrue(list.AsSpan().IsEmpty);
        Assert.AreEqual(0, arrays.RentCount);
    }

    [TestMethod]
    public void Add_GrowsByDoublingAndKeepsOrder()
    {
        RecordingArrayPool<int> arrays = new(n => n);
        using PooledList<int> list = new(arrays);

        for (int i = 0; i < 100; i++)
        {
            list.Add(i);
        }

        Assert.AreEqual(100, list.Count);
        Assert.AreEqual(128, list.Capacity);
        CollectionAssert.AreEqual(Enumerable.Range(0, 100).ToArray(), list.AsSpan().ToArray());
        Assert.AreEqual(6, arrays.RentCount, "4, 8, 16, 32, 64, 128");
        Assert.HasCount(5, arrays.Returns, "Each outgrown array goes back.");
    }

    [TestMethod]
    public void Indexer_ReturnsWritableReference()
    {
        using PooledList<int> list = new();
        list.Add(1);
        list.Add(2);

        list[1] = 20;
        ref int first = ref list[0];
        first = 10;

        Assert.AreEqual(10, list[0]);
        Assert.AreEqual(20, list[1]);
    }

    [TestMethod]
    [DataRow(-1)]
    [DataRow(2)]
    [DataRow(int.MinValue)]
    [DataRow(int.MaxValue)]
    public void Indexer_OutsideCount_Throws(int index)
    {
        using PooledList<int> list = new();
        list.Add(1);
        list.Add(2);

        Assert.ThrowsExactly<ArgumentOutOfRangeException>(() => list[index]);
    }

    [TestMethod]
    public void Indexer_SlotPastCountInsideCapacity_Throws()
    {
        using PooledList<int> list = new();
        list.Add(1);

        Assert.IsGreaterThan(1, list.Capacity);
        Assert.ThrowsExactly<ArgumentOutOfRangeException>(() => list[1]);
    }

    [TestMethod]
    public void Clear_KeepsArrayAndResetsCount()
    {
        RecordingArrayPool<int> arrays = new(n => n);
        using PooledList<int> list = new(arrays);
        list.Add(1);

        list.Clear();

        Assert.AreEqual(0, list.Count);
        Assert.AreEqual(4, list.Capacity);
        Assert.IsEmpty(arrays.Returns);
        list.Add(7);
        Assert.AreEqual(7, list[0]);
    }

    [TestMethod]
    public void Clear_ReferenceElements_ReleasesReferences()
    {
        RecordingArrayPool<string> arrays = new(n => n);
        PooledList<string> list = new(arrays);
        list.Add("a");
        list.Add("b");

        list.Clear();
        list.Dispose();

        Assert.IsTrue(arrays.Returns.Single().Snapshot.All(s => s is null));
    }

    [TestMethod]
    public void Dispose_ReferenceElements_ClearsBeforeReturn()
    {
        RecordingArrayPool<string> arrays = new(n => n);
        PooledList<string> list = new(arrays);
        for (int i = 0; i < 6; i++)
        {
            list.Add(i.ToString(System.Globalization.CultureInfo.InvariantCulture));
        }

        list.Dispose();

        Assert.HasCount(2, arrays.Returns, "The outgrown 4-slot array and the final 8-slot array.");
        Assert.IsTrue(arrays.Returns.All(r => r.Snapshot.All(s => s is null)));
    }

    [TestMethod]
    public void Dispose_ValueElements_AreNotCleared()
    {
        // §5.5: offset tables are not cleared on return.
        RecordingArrayPool<int> arrays = new(n => n);
        PooledList<int> list = new(arrays);
        list.Add(42);

        list.Dispose();

        Assert.AreEqual(42, arrays.Returns.Single().Snapshot[0]);
    }

    [TestMethod]
    public void ClearOnReturn_ValueElements_ZeroedOnDisposeAndGrowth()
    {
        RecordingArrayPool<int> arrays = new(n => n);
        PooledList<int> list = new(arrays, clearOnReturn: true);
        for (int i = 1; i <= 6; i++)
        {
            list.Add(i);
        }

        list.Dispose();

        Assert.HasCount(2, arrays.Returns, "The outgrown 4-slot array and the final 8-slot array.");
        Assert.IsTrue(arrays.Returns.All(r => r.Snapshot.All(v => v == 0)));
    }

    [TestMethod]
    public void ClearOnReturn_ClearThenDispose_ReturnsNoStaleElements()
    {
        RecordingArrayPool<int> arrays = new(n => n);
        PooledList<int> list = new(arrays, clearOnReturn: true);
        list.Add(42);
        list.Add(43);

        list.Clear();
        list.Add(7);
        list.Dispose();

        int[] snapshot = arrays.Returns.Single().Snapshot;
        Assert.IsTrue(snapshot.All(v => v == 0), "Slot 1 held 43 before Clear and must not survive it.");
    }

    [TestMethod]
    public void ClearOnReturnOff_ClearThenDispose_KeepsValueElements()
    {
        RecordingArrayPool<int> arrays = new(n => n);
        PooledList<int> list = new(arrays);
        list.Add(42);
        list.Add(43);

        list.Clear();
        list.Dispose();

        CollectionAssert.AreEqual(UnclearedSnapshot, arrays.Returns.Single().Snapshot);
    }

    [TestMethod]
    public void ClearOnReturnOff_ReferenceElements_StillCleared()
    {
        RecordingArrayPool<string> arrays = new(n => n);
        PooledList<string> list = new(arrays, clearOnReturn: false);
        list.Add("a");

        list.Dispose();

        Assert.IsNull(arrays.Returns.Single().Snapshot[0]);
    }

    [TestMethod]
    public void Dispose_Twice_ReturnsArrayOnce()
    {
        RecordingArrayPool<int> arrays = new(n => n);
        PooledList<int> list = new(arrays);
        list.Add(1);

        list.Dispose();
        list.Dispose();

        Assert.HasCount(1, arrays.Returns);
        Assert.AreEqual(0, list.Count);
        Assert.AreEqual(0, list.Capacity);
    }

    [TestMethod]
    public void Dispose_ThenAdd_RentsAgain()
    {
        RecordingArrayPool<int> arrays = new(n => n);
        using PooledList<int> list = new(arrays);
        list.Add(1);
        list.Dispose();

        list.Add(2);

        Assert.AreEqual(1, list.Count);
        Assert.AreEqual(2, list[0]);
        Assert.AreEqual(2, arrays.RentCount);
    }

    [TestMethod]
    public void Dispose_NeverUsed_ReturnsNothing()
    {
        RecordingArrayPool<int> arrays = new(n => n);
        PooledList<int> list = new(arrays);

        list.Dispose();

        Assert.IsEmpty(arrays.Returns);
    }
}
