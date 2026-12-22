using EccentricWare.Web3.DataTypes;

namespace EccentricWare.Web3.RPC.Tests;

[TestClass]
public sealed class DataTypesReferenceTests
{
    [TestMethod]
    public void DataTypesPackage_IsReachableFromTests()
    {
        Assert.IsTrue(uint256.TryParse("0x1a", null, out var value));
        Assert.AreEqual(26UL, (ulong)value);
    }
}
