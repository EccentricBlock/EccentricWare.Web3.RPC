namespace EccentricWare.Web3.RPC.Evm.TypedData;

/// <summary>The permit type a recogniser identified in a typed-data document.</summary>
public enum EvmTypedDataKind : byte
{
    /// <summary>No recogniser matched.</summary>
    Unrecognised = 0,

    /// <summary>An ERC-2612 <c>Permit</c>.</summary>
    Erc2612Permit = 1,

    /// <summary>A DAI-style <c>Permit</c>.</summary>
    DaiPermit = 2,

    /// <summary>A Permit2 <c>PermitSingle</c>.</summary>
    Permit2Single = 3,

    /// <summary>A Permit2 <c>PermitBatch</c>.</summary>
    Permit2Batch = 4,

    /// <summary>A Permit2 <c>PermitTransferFrom</c>.</summary>
    Permit2TransferFrom = 5,

    /// <summary>A Permit2 <c>PermitBatchTransferFrom</c>.</summary>
    Permit2BatchTransferFrom = 6,

    /// <summary>A Permit2 <c>PermitWitnessTransferFrom</c>.</summary>
    Permit2WitnessTransferFrom = 7,

    /// <summary>A Permit2 <c>PermitBatchWitnessTransferFrom</c>.</summary>
    Permit2BatchWitnessTransferFrom = 8,
}
