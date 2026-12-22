namespace EccentricWare.Web3.RPC.Proxy;

/// <summary>What the merger does with an error the node returns (§11.5).</summary>
public enum UpstreamErrorPolicy : byte
{
    /// <summary>Keep the code, cap and escape the message, and keep <c>data</c> only for codes 3 to 6.</summary>
    Sanitise = 0,

    /// <summary>Relay the error unchanged.</summary>
    PassThrough = 1,

    /// <summary>Replace the error with a configured one.</summary>
    Replace = 2,
}
