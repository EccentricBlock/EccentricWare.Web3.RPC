namespace EccentricWare.Web3.RPC.Parsing;

/// <summary>The outcome of <see cref="JsonUnescaper.Unescape"/>.</summary>
internal enum JsonUnescapeStatus : byte
{
    /// <summary>The destination holds the decoded bytes.</summary>
    Success = 0,

    /// <summary>
    /// The source has an unknown escape, a truncated escape, a non-hex digit in <c>\uXXXX</c>,
    /// or a lone or reversed surrogate escape.
    /// </summary>
    InvalidEscape = 1,

    /// <summary>The decoded bytes do not fit. A destination of <c>source.Length</c> bytes never gives this status.</summary>
    DestinationTooSmall = 2,
}
