namespace EccentricWare.Web3.RPC.Pipeline;

/// <summary>What the pipeline does when an interceptor or middleware throws (§12.6).</summary>
public enum RpcInterceptorFailurePolicy : byte
{
    /// <summary>Reject or replace every affected message with -32603.</summary>
    FailClosed = 0,

    /// <summary>Contain the fault and carry on as if the interceptor had not run.</summary>
    Ignore = 1,
}
