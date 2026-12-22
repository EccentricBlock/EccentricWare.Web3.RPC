namespace EccentricWare.Web3.RPC;

/// <summary>Where a parse failed and why.</summary>
/// <param name="Status">The payload-level status. A parse method returns the same value.</param>
/// <param name="Offset">The absolute byte offset of the fault in the payload.</param>
/// <param name="MessageIndex">The index of the failing message, or -1 for a payload-level fault.</param>
public readonly record struct RpcParseError(RpcParseStatus Status, int Offset, int MessageIndex);
