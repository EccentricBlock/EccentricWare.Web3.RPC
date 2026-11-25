namespace EccentricWare.Web3.RPC.Proxy;

/// <summary>How the forward builder writes a forwarded message (§11.4).</summary>
public enum ForwardBody : byte
{
    /// <summary>Follow the parse profile: <c>Strict</c> forwards <see cref="Raw"/>; <c>Compatible</c> and <c>Permissive</c> forward <see cref="Canonical"/>.</summary>
    ProfileDefault = 0,

    /// <summary>Forward the bytes the parser inspected.</summary>
    Raw = 1,

    /// <summary>Rewrite the message into canonical form, so the node receives what the library interpreted.</summary>
    Canonical = 2,
}
