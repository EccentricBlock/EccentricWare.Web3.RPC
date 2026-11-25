namespace EccentricWare.Web3.RPC.Methods;

/// <summary>A method's operational load on the node (§8.1). Policy tests costs for equality; the order carries no meaning.</summary>
public enum RpcCost : byte
{
    /// <summary>Low load.</summary>
    Low = 1,

    /// <summary>Medium load.</summary>
    Medium = 2,

    /// <summary>High load.</summary>
    High = 3,

    /// <summary>No upper bound, such as tracing.</summary>
    Unbounded = 4,
}
