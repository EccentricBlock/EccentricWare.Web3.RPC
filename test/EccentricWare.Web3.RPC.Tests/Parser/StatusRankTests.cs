namespace EccentricWare.Web3.RPC.Tests.Parser;

/// <summary>§6.8: the lowest status value wins, and Success never replaces a fault.</summary>
[TestClass]
public sealed class StatusRankTests
{
    [TestMethod]
    public void Outranks_PrefersAnyFaultOverNothing_ThenTheLowerValue()
    {
        Assert.IsTrue(StatusRank.Outranks(RpcMessageStatus.UnknownMember, RpcMessageStatus.Success));
        Assert.IsTrue(StatusRank.Outranks(RpcMessageStatus.NotAnObject, RpcMessageStatus.UnknownMember));
        Assert.IsFalse(StatusRank.Outranks(RpcMessageStatus.UnknownMember, RpcMessageStatus.NotAnObject));
        Assert.IsFalse(StatusRank.Outranks(RpcMessageStatus.Success, RpcMessageStatus.UnknownMember), "Success is not a fault");
        Assert.IsFalse(StatusRank.Outranks(RpcMessageStatus.UnknownMember, RpcMessageStatus.UnknownMember), "a tie keeps the first");

        Assert.IsTrue(StatusRank.Outranks(RpcParseStatus.DuplicateId, RpcParseStatus.Success));
        Assert.IsFalse(StatusRank.Outranks(RpcParseStatus.Success, RpcParseStatus.DuplicateId));
    }

    [TestMethod]
    public void Lowest_IsIndependentOfTheOrderTheBatchChecksRun()
    {
        RpcParseError none = new(RpcParseStatus.Success, 0, -1);
        RpcParseError duplicate = new(RpcParseStatus.DuplicateId, 9, 2);
        RpcParseError mixed = new(RpcParseStatus.MixedBatch, 5, 1);
        RpcParseError invalid = new(RpcParseStatus.InvalidItem, 3, 0);
        RpcParseError[][] orders = [[duplicate, mixed, invalid], [invalid, mixed, duplicate], [mixed, invalid, duplicate]];
        foreach (RpcParseError[] order in orders)
        {
            Assert.AreEqual(invalid, order.Aggregate(none, StatusRank.Lowest));
        }

        Assert.AreEqual(mixed, StatusRank.Lowest(duplicate, mixed));
        Assert.AreEqual(duplicate, StatusRank.Lowest(duplicate, none));
    }
}
