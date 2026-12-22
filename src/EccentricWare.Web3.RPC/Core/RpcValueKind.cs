namespace EccentricWare.Web3.RPC;

/// <summary>The member that <see cref="RpcMessage.ValueRange"/> points at.</summary>
public enum RpcValueKind : byte
{
    /// <summary>The message has no <c>params</c>, <c>result</c> or <c>error</c> member.</summary>
    None = 0,

    /// <summary>The <c>params</c> token.</summary>
    Params = 1,

    /// <summary>The <c>result</c> token.</summary>
    Result = 2,

    /// <summary>The <c>error</c> token.</summary>
    Error = 3,
}
