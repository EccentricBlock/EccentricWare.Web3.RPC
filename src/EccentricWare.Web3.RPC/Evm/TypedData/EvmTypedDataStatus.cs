namespace EccentricWare.Web3.RPC.Evm.TypedData;

/// <summary>The result of reading an EIP-712 typed-data document.</summary>
public enum EvmTypedDataStatus : byte
{
    /// <summary>The document is valid.</summary>
    Success = 0,

    /// <summary>The message has no typed-data parameter.</summary>
    NotApplicable = 1,

    /// <summary>The document is not valid typed-data JSON.</summary>
    InvalidDocument = 2,

    /// <summary>The <c>types</c> member is invalid.</summary>
    InvalidTypes = 3,

    /// <summary>The <c>domain</c> member is invalid.</summary>
    InvalidDomain = 4,

    /// <summary>The <c>message</c> member does not match its type.</summary>
    InvalidMessage = 5,

    /// <summary>The document exceeds a limit.</summary>
    LimitExceeded = 6,

    /// <summary>The document uses the legacy array form, which the library does not parse.</summary>
    Legacy = 7,
}
