namespace EccentricWare.Web3.RPC.Parsing;

/// <summary>
/// The rules of one <see cref="RpcDialect"/> (§6.6, Appendix F): which flags become safe for raw forwarding, which
/// non-ASCII key bytes are accepted, and the node release the rules were verified against. Dialects never relax an
/// invariant, and canonical forwarding ignores them.
/// </summary>
public sealed record RpcDialectInfo
{
    // Indexed by RpcDialect. Built once, so For allocates nothing.
    private static readonly RpcDialectInfo[] ByDialect =
    [
        new(RpcDialect.Unknown, RpcMessageFlags.None, acceptsGoFoldKeyBytes: false, verifiedAgainst: null),

        // F9: Go folds exactly ASCII letters, U+017F and U+212A, so geth reads fold variants as the library does.
        // F10, §8.2 and the Draft 0.5 corrections in Appendix E verify the geth claims against v1.17.10.
        new(RpcDialect.Geth, RpcMessageFlags.KeyFoldVariant, acceptsGoFoldKeyBytes: true, verifiedAgainst: "geth v1.17.10"),

        // §6.6: no relaxation until the differential job verifies these nodes (§17.4) [U].
        new(RpcDialect.Nethermind, RpcMessageFlags.None, acceptsGoFoldKeyBytes: false, verifiedAgainst: null),
        new(RpcDialect.Reth, RpcMessageFlags.None, acceptsGoFoldKeyBytes: false, verifiedAgainst: null),
        new(RpcDialect.Erigon, RpcMessageFlags.None, acceptsGoFoldKeyBytes: false, verifiedAgainst: null),
        new(RpcDialect.Besu, RpcMessageFlags.None, acceptsGoFoldKeyBytes: false, verifiedAgainst: null),
    ];

    private RpcDialectInfo(RpcDialect dialect, RpcMessageFlags rawForwardingSafeFlags, bool acceptsGoFoldKeyBytes, string? verifiedAgainst)
    {
        Dialect = dialect;
        RawForwardingSafeFlags = rawForwardingSafeFlags;
        AcceptsGoFoldKeyBytes = acceptsGoFoldKeyBytes;
        VerifiedAgainst = verifiedAgainst;
    }

    /// <summary>The dialect these rules describe.</summary>
    public RpcDialect Dialect { get; }

    /// <summary>
    /// The flags this dialect removes from <see cref="RpcFlagSets.RawForwardingUnsafe"/>: <c>KeyFoldVariant</c> for
    /// geth, none for the others.
    /// </summary>
    public RpcMessageFlags RawForwardingSafeFlags { get; }

    /// <summary>
    /// Whether keys may contain the two non-ASCII Go fold variants, <c>ſ</c> (U+017F) and <c>K</c> (U+212A). Any
    /// other byte at or above 0x80 in an envelope or validated-object key still gives <c>NonAsciiKey</c>. When false,
    /// every such byte gives <c>NonAsciiKey</c> (I13).
    /// </summary>
    public bool AcceptsGoFoldKeyBytes { get; }

    /// <summary>
    /// The node and release the rules were verified against, such as <c>geth v1.17.10</c>, or null when nothing is
    /// verified and nothing is relaxed. Older releases of a pinned node are unsupported; use
    /// <see cref="RpcDialect.Unknown"/> with them.
    /// </summary>
    public string? VerifiedAgainst { get; }

    /// <summary>Returns the rules for <paramref name="dialect"/>. Allocates nothing.</summary>
    /// <param name="dialect">The dialect.</param>
    /// <returns>
    /// The dialect's rules. An undefined value gets the <see cref="RpcDialect.Unknown"/> rules, which relax nothing.
    /// </returns>
    public static RpcDialectInfo For(RpcDialect dialect) =>
        (uint)dialect < (uint)ByDialect.Length ? ByDialect[(int)dialect] : ByDialect[(int)RpcDialect.Unknown];
}
