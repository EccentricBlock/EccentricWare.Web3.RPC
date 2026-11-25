namespace EccentricWare.Web3.RPC;

/// <summary>What a response interceptor does with one response message (§12.3).</summary>
public enum RpcResponseAction : byte
{
    /// <summary>Relay the message unchanged.</summary>
    Continue = 0,

    /// <summary>Replace the message's result with validated JSON.</summary>
    ReplaceResult = 1,

    /// <summary>Turn the message into an error response.</summary>
    ReplaceError = 2,

    /// <summary>Do not deliver the message. Server notifications only.</summary>
    DropNotification = 3,
}
