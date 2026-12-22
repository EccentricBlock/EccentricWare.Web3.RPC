namespace EccentricWare.Web3.RPC.Evm.Results;

/// <summary>The state of a result enumerator.</summary>
public enum EvmEnumeratorStatus : byte
{
    /// <summary>The enumerator holds a valid element.</summary>
    Success = 0,

    /// <summary>The enumerator passed the last element.</summary>
    Ended = 1,

    /// <summary>The current element is invalid; the enumerator stops.</summary>
    InvalidElement = 2,
}
