namespace EccentricWare.Web3.RPC;

/// <summary>
/// §6.8: when several faults apply, the lowest status value is reported. <c>Success</c> (0) means no fault, so it never
/// replaces one.
/// </summary>
internal static class StatusRank
{
    /// <summary>Whether <paramref name="candidate"/> replaces <paramref name="current"/>.</summary>
    /// <returns><see langword="true"/> when nothing is recorded yet, or the candidate is a fault with a lower value.</returns>
    internal static bool Outranks(RpcMessageStatus candidate, RpcMessageStatus current) =>
        current == RpcMessageStatus.Success || (candidate != RpcMessageStatus.Success && candidate < current);

    /// <inheritdoc cref="Outranks(RpcMessageStatus, RpcMessageStatus)"/>
    internal static bool Outranks(RpcParseStatus candidate, RpcParseStatus current) =>
        current == RpcParseStatus.Success || (candidate != RpcParseStatus.Success && candidate < current);

    /// <summary>The error whose status outranks the other's; <paramref name="current"/> on a tie.</summary>
    internal static RpcParseError Lowest(RpcParseError current, RpcParseError candidate) =>
        Outranks(candidate.Status, current.Status) ? candidate : current;
}
