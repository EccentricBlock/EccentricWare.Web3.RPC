namespace EccentricWare.Web3.RPC.Writing;

/// <summary>The result of a <c>Try*</c> writer call (§11.1). After any failure the writer is faulted, and later calls return <see cref="InvalidState"/>.</summary>
public enum RpcWriteStatus : byte
{
    /// <summary>The writer wrote the output.</summary>
    Success = 0,

    /// <summary>The buffer pool refused a rent because the outstanding-bytes budget is spent.</summary>
    ResourceExhausted = 1,

    /// <summary>The writer is faulted, finished, or the call does not fit its current state.</summary>
    InvalidState = 2,

    /// <summary>An argument is invalid, such as a JSON value that is not well-formed.</summary>
    InvalidArgument = 3,

    /// <summary>The canonicaliser cannot rewrite the message, so the library must not forward it.</summary>
    NotCanonicalisable = 4,
}
