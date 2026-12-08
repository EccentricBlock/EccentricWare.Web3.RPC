namespace EccentricWare.Web3.RPC.Evm.RawTx;

/// <summary>The result of computing a raw transaction's signing hash.</summary>
public enum EvmSigningHashStatus : byte
{
    /// <summary>The hash was computed.</summary>
    Success = 0,

    /// <summary>The transaction has not been decoded.</summary>
    NotDecoded = 1,

    /// <summary>The transaction type is not one the library hashes.</summary>
    UnsupportedType = 2,

    /// <summary>The signature values are out of bounds.</summary>
    InvalidSignature = 3,

    /// <summary>The signing payload does not fit in the arena.</summary>
    ArenaExhausted = 4,
}
