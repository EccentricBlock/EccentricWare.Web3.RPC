using System.Diagnostics.CodeAnalysis;

namespace EccentricWare.Web3.RPC.Methods;

/// <summary>
/// Maps method names to descriptors and <see cref="RpcMethodId"/>s (§8.2). Build one with
/// <see cref="RpcMethodRegistryBuilder"/> and share it: a registry is immutable and thread-safe. Ids are local to the
/// registry that assigned them, so every envelope records the registry that parsed it.
/// </summary>
/// <remarks>
/// P1 builds only empty registries: every lookup misses, and every message is <c>Unlisted</c> with <c>OpaqueParams</c>.
/// shortcut: registries hold no descriptors, add descriptors, Appendix A and the §8.3 rules in P2.
/// </remarks>
public sealed class RpcMethodRegistry
{
    internal RpcMethodRegistry()
    {
    }

    /// <summary>The number of descriptors, prefix rules included. 0 until P2.</summary>
    [SuppressMessage("Performance", "CA1822:Mark members as static", Justification = "P2 reads the instance's descriptor table.")]
    public int Count => 0;

    /// <summary>Looks up an unescaped method name. Allocates nothing.</summary>
    /// <param name="unescapedName">The method name after unescaping.</param>
    /// <param name="match">The classification: <see cref="RpcMethodMatch.Unmatched"/> on a miss.</param>
    /// <returns>Whether a descriptor matched. Always <see langword="false"/> in P1.</returns>
    [SuppressMessage("Performance", "CA1822:Mark members as static", Justification = "P2 reads the instance's lookup tables.")]
    internal bool TryLookup(ReadOnlySpan<byte> unescapedName, out RpcMethodMatch match)
    {
        _ = unescapedName;
        match = RpcMethodMatch.Unmatched;
        return false;
    }
}
