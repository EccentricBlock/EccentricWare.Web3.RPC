namespace EccentricWare.Web3.RPC;

/// <summary>What the library does with one request message when it merges the reply (§11.3).</summary>
public enum RpcDisposition : byte
{
    /// <summary>Nobody decided. The merge writes an error (-32603 <c>Request not processed</c>): an undecided message never reaches the node.</summary>
    Undecided = 0,

    /// <summary>Send the message to the node and relay its result or error.</summary>
    Forward = 1,

    /// <summary>Answer with a local error. The parser sets this for every message whose status is not <see cref="RpcMessageStatus.Success"/>.</summary>
    Reject = 2,

    /// <summary>Answer with a local result, for example a cache hit.</summary>
    RespondLocally = 3,

    /// <summary>Send nothing. Valid notifications only.</summary>
    Drop = 4,
}
