namespace EccentricWare.Web3.RPC.Proxy;

/// <summary>How the forward builder treats request ids (§11.4).</summary>
public enum ForwardIdMode : byte
{
    /// <summary>Replace each id with an allocated integer and restore the client's id in the reply.</summary>
    Rewrite = 0,

    /// <summary>Keep the client's id. Allowed only for a single non-batch message.</summary>
    Preserve = 1,
}
