using EccentricWare.Web3.RPC.Writing;

namespace EccentricWare.Web3.RPC.Tests.CoreTypes;

[TestClass]
public sealed class ContractTypeTests
{
    // Spec §11.8 table, transcribed. Codes 5, 6 and -38000 to -38099 have no names in the spec.
    [TestMethod]
    [DataRow("ParseError", -32700)]
    [DataRow("InvalidRequest", -32600)]
    [DataRow("MethodNotFound", -32601)]
    [DataRow("InvalidParams", -32602)]
    [DataRow("InternalError", -32603)]
    [DataRow("InvalidInput", -32000)]
    [DataRow("ResourceNotFound", -32001)]
    [DataRow("ResourceUnavailable", -32002)]
    [DataRow("TransactionRejected", -32003)]
    [DataRow("MethodNotSupported", -32004)]
    [DataRow("LimitExceeded", -32005)]
    [DataRow("JsonRpcVersionNotSupported", -32006)]
    [DataRow("ExecutionReverted", 3)]
    [DataRow("SyncTimeout", 4)]
    public void RpcErrorCode_MatchesSpecTable(string name, int code)
    {
        Assert.AreEqual(code, (int)Enum.Parse<RpcErrorCode>(name));
    }

    [TestMethod]
    public void RpcErrorCode_IsIntBackedWithFourteenNames()
    {
        Assert.AreEqual(typeof(int), Enum.GetUnderlyingType(typeof(RpcErrorCode)));
        Assert.HasCount(14, Enum.GetNames<RpcErrorCode>());
        Assert.HasCount(14, Enum.GetValues<RpcErrorCode>().Distinct().ToArray());
    }

    [TestMethod]
    public void RpcParseError_HoldsSpecMembers()
    {
        RpcParseError error = new(RpcParseStatus.InvalidJson, 17, -1);

        Assert.AreEqual(RpcParseStatus.InvalidJson, error.Status);
        Assert.AreEqual(17, error.Offset);
        Assert.AreEqual(-1, error.MessageIndex);
        Assert.AreEqual(new RpcParseError(RpcParseStatus.InvalidJson, 17, -1), error);
        Assert.AreNotEqual(error with { MessageIndex = 0 }, error);
    }

    [TestMethod]
    public void RpcParseError_Default_IsSuccessAtZero()
    {
        RpcParseError error = default;

        Assert.AreEqual(RpcParseStatus.Success, error.Status);
        Assert.AreEqual(0, error.Offset);
        Assert.AreEqual(0, error.MessageIndex);
    }

    [TestMethod]
    public void RpcParseContext_OptionalIdsDefaultToZero()
    {
        RpcParseContext context = new(RpcProtocol.Evm, RpcTransportKind.Http);

        Assert.AreEqual(RpcProtocol.Evm, context.Protocol);
        Assert.AreEqual(RpcTransportKind.Http, context.Transport);
        Assert.AreEqual(0L, context.ExchangeId);
        Assert.AreEqual(0L, context.ConnectionId);
    }

    [TestMethod]
    public void RpcParseContext_HoldsEveryMember()
    {
        RpcParseContext context = new(RpcProtocol.Solana, RpcTransportKind.WebSocket, long.MaxValue, long.MinValue);

        Assert.AreEqual(RpcProtocol.Solana, context.Protocol);
        Assert.AreEqual(RpcTransportKind.WebSocket, context.Transport);
        Assert.AreEqual(long.MaxValue, context.ExchangeId);
        Assert.AreEqual(long.MinValue, context.ConnectionId);
    }

    [TestMethod]
    public void RpcParseContext_Default_HasUnknownProtocol()
    {
        // The parser rejects Unknown (§7.1), so a default context can never parse.
        Assert.AreEqual(RpcProtocol.Unknown, default(RpcParseContext).Protocol);
    }
}
