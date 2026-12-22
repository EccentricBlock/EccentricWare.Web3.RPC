namespace EccentricWare.Web3.RPC.Methods;

/// <summary>
/// The classification a registry lookup gives a method name: what the walk copies into the message. A miss gives
/// <see cref="Unmatched"/>, the §8.3 "(none)" row.
/// </summary>
internal readonly record struct RpcMethodMatch(
    RpcMethodId Id,
    RpcIntent Intent,
    RpcCost Cost,
    RpcRiskLevel RiskLevel,
    RpcMethodFlags MethodFlags,
    RpcMessageFlags MessageFlags)
{
    /// <summary>
    /// A method that matched no descriptor (§8.3, row (none)): id 0, intent Unknown, cost and risk High, flag Unlisted. The
    /// message gets OpaqueParams (no schema checks its params), so they count as uninspected (InspectionIncomplete).
    /// </summary>
    public static RpcMethodMatch Unmatched { get; } = new(
        RpcMethodId.None,
        RpcIntent.Unknown,
        RpcCost.High,
        RpcRiskLevel.High,
        RpcMethodFlags.Unlisted,
        RpcMessageFlags.OpaqueParams);
}
