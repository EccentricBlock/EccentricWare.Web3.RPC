namespace EccentricWare.Web3.RPC.Correlation;

/// <summary>The result of matching a response envelope to what was sent (§10.3).</summary>
public enum RpcCorrelationStatus : byte
{
    /// <summary>Every entry that expects an answer got exactly one.</summary>
    Success = 0,

    /// <summary>The expectation has nothing to correlate.</summary>
    NotApplicable = 1,

    /// <summary>An answer is missing, duplicated, or has an unknown id.</summary>
    Mismatch = 2,

    /// <summary>Without a plan, the request ids are duplicated or <c>null</c>, so answers cannot be matched.</summary>
    Ambiguous = 3,

    /// <summary>A body arrived where none was expected, such as after notifications only.</summary>
    UnexpectedBody = 4,

    /// <summary>The response is a batch where a single answer was expected, or the reverse.</summary>
    ShapeMismatch = 5,

    /// <summary>The node rejected the whole batch.</summary>
    UpstreamBatchRejected = 6,

    /// <summary>The request and response envelopes come from different method registries.</summary>
    RegistryMismatch = 7,
}
