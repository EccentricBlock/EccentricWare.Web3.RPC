namespace EccentricWare.Web3.RPC.Tests.CoreTypes;

[TestClass]
public sealed class JsonRangeTests
{
    [TestMethod]
    public void Constructor_StoresOffsetAndLength()
    {
        JsonRange range = new(10, 5);

        Assert.AreEqual(10, range.Offset);
        Assert.AreEqual(5, range.Length);
        Assert.AreEqual(15, range.End);
        Assert.IsFalse(range.IsEmpty);
    }

    [TestMethod]
    public void Default_IsEmptyRangeAtZero()
    {
        JsonRange range = default;

        Assert.AreEqual(0, range.Offset);
        Assert.AreEqual(0, range.Length);
        Assert.AreEqual(0, range.End);
        Assert.IsTrue(range.IsEmpty);
        Assert.AreEqual(new JsonRange(0, 0), range);
    }

    [TestMethod]
    [DataRow(0, 0)]
    [DataRow(int.MaxValue, 0)]
    [DataRow(0, int.MaxValue)]
    [DataRow(int.MaxValue - 1, 1)]
    [DataRow(1, int.MaxValue - 1)]
    [DataRow(1 << 30, (1 << 30) - 1)]
    public void Constructor_AcceptsRangesEndingAtOrBeforeIntMax(int offset, int length)
    {
        JsonRange range = new(offset, length);

        Assert.AreEqual(offset, range.Offset);
        Assert.AreEqual(length, range.Length);
        Assert.AreEqual((long)offset + length, range.End);
        Assert.AreEqual(length == 0, range.IsEmpty);
    }

    [TestMethod]
    [DataRow(-1, 0, "offset")]
    [DataRow(int.MinValue, 0, "offset")]
    [DataRow(int.MinValue, int.MaxValue, "offset")]
    [DataRow(-1, -1, "offset")]
    [DataRow(0, -1, "length")]
    [DataRow(5, int.MinValue, "length")]
    [DataRow(1, int.MaxValue, "length")]
    [DataRow(int.MaxValue, 1, "length")]
    [DataRow(int.MaxValue, int.MaxValue, "length")]
    public void Constructor_RejectsNegativeOrOverflowingRange(int offset, int length, string parameter)
    {
        ArgumentOutOfRangeException exception = Assert.ThrowsExactly<ArgumentOutOfRangeException>(() => new JsonRange(offset, length));

        Assert.AreEqual(parameter, exception.ParamName);
    }

    [TestMethod]
    public void Equality_ComparesOffsetAndLength()
    {
        JsonRange a = new(3, 4);
        JsonRange same = new(3, 4);
        JsonRange otherOffset = new(4, 4);
        JsonRange otherLength = new(3, 5);

        Assert.IsTrue(a == same);
        Assert.IsFalse(a != same);
        Assert.IsTrue(a.Equals(same));
        Assert.IsTrue(a.Equals((object)same));
        Assert.AreEqual(a.GetHashCode(), same.GetHashCode());

        Assert.IsTrue(a != otherOffset);
        Assert.IsTrue(a != otherLength);
        Assert.IsFalse(a.Equals(otherOffset));
        Assert.IsFalse(a.Equals((object)otherLength));
        Assert.IsFalse(a.Equals(null));
        Assert.IsFalse(a.Equals((object)3));
    }

    [TestMethod]
    public void Equality_SwappedFieldsAreDifferent()
    {
        Assert.AreNotEqual(new JsonRange(1, 2), new JsonRange(2, 1));
    }
}
