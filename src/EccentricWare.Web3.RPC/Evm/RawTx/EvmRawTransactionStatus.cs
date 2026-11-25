namespace EccentricWare.Web3.RPC.Evm.RawTx;

/// <summary>The result of decoding a raw transaction (§9.9). Treat <see cref="UnsupportedType"/> as deny (§15.3).</summary>
public enum EvmRawTransactionStatus : byte
{
    /// <summary>The transaction decoded.</summary>
    Success = 0,

    /// <summary>The message carries no raw transaction.</summary>
    NotApplicable = 1,

    /// <summary>The parameter fails the <c>DATA</c> grammar.</summary>
    InvalidHex = 2,

    /// <summary>The transaction type is not one the library decodes.</summary>
    UnsupportedType = 3,

    /// <summary>The blob network wrapper is malformed.</summary>
    MalformedWrapper = 4,

    /// <summary>The blob sidecar does not match the transaction.</summary>
    SidecarMismatch = 5,

    /// <summary>The transaction's RLP is malformed.</summary>
    MalformedTransaction = 6,

    /// <summary>The decoded bytes do not fit in the arena.</summary>
    ArenaExhausted = 7,
}
