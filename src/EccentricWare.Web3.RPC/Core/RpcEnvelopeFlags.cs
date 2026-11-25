using System.Diagnostics.CodeAnalysis;

namespace EccentricWare.Web3.RPC;

/// <summary>Notable facts about a whole payload that the parser accepted.</summary>
[SuppressMessage("Naming", "CA1711:Identifiers should not have incorrect suffix", Justification = "Normative name from spec Appendix F.")]
[Flags]
public enum RpcEnvelopeFlags : uint
{
    /// <summary>No flags.</summary>
    None = 0,

    /// <summary>The parser stripped a leading UTF-8 byte-order mark.</summary>
    BomStripped = 1,

    /// <summary>The envelope reads caller-owned memory without copying it. The caller keeps that memory unmodified until disposal.</summary>
    Borrowed = 2,

    /// <summary>The library wrote a new payload for this envelope, for example after applying response actions.</summary>
    Rewritten = 4,

    /// <summary>The transport reported a content type other than JSON.</summary>
    ContentTypeUnexpected = 8,
}
