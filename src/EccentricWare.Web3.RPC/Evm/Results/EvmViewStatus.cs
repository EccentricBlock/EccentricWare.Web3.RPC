namespace EccentricWare.Web3.RPC.Evm.Results;

/// <summary>The result of reading a field through a typed result view.</summary>
public enum EvmViewStatus : byte
{
    /// <summary>The value is present and valid.</summary>
    Success = 0,

    /// <summary>The value is <c>null</c>.</summary>
    Null = 1,

    /// <summary>The JSON type differs from the one the view expects.</summary>
    WrongKind = 2,

    /// <summary>The object or array does not have the expected shape.</summary>
    InvalidShape = 3,

    /// <summary>The object has duplicate keys. The view resolved them last-wins, as JavaScript clients do.</summary>
    DuplicateKey = 4,

    /// <summary>The value fails its grammar.</summary>
    InvalidValue = 5,

    /// <summary>The value nests deeper than the view allows.</summary>
    DepthExceeded = 6,
}
