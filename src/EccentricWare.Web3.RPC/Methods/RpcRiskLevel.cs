namespace EccentricWare.Web3.RPC.Methods;

/// <summary>A coarse default risk, assigned per method and overridable (§8.1). Policy tests risk levels for equality; the order carries no meaning.</summary>
public enum RpcRiskLevel : byte
{
    /// <summary>Low risk.</summary>
    Low = 1,

    /// <summary>Medium risk.</summary>
    Medium = 2,

    /// <summary>High risk.</summary>
    High = 3,

    /// <summary>Critical risk, such as node administration or signing with node keys.</summary>
    Critical = 4,
}
