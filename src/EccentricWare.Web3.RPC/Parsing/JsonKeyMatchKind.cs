namespace EccentricWare.Web3.RPC.Parsing;

/// <summary>The outcome of <see cref="JsonKeyMatcher.Match"/>.</summary>
internal enum JsonKeyMatchKind : byte
{
    /// <summary>The key is not in the table, exactly or by Go fold.</summary>
    None = 0,

    /// <summary>The key equals a known key byte for byte after unescaping.</summary>
    Exact = 1,

    /// <summary>The key folds to a known key (§2 "Folds to") without being identical to it.</summary>
    FoldOnly = 2,

    /// <summary>The key has an invalid escape (I8). No match was attempted.</summary>
    InvalidEscape = 3,
}
