namespace EccentricWare.Web3.RPC.Parsing;

/// <summary>
/// Why <see cref="JsonTokenizer"/> stopped before the root value closed. <see cref="DepthExceeded"/> maps to a
/// depth status; every other non-<see cref="None"/> value is malformed JSON and maps to <c>InvalidJson</c> (§6.1, I2).
/// <see cref="InvalidArgument"/> is a caller bug, not an input fault.
/// <see cref="JsonTokenizer.ErrorOffset"/> holds the absolute offset of the first offending byte.
/// </summary>
internal enum JsonTokenizerError : byte
{
    /// <summary>No error.</summary>
    None = 0,

    /// <summary>The input ended inside a value or container. The offset is the end of the input.</summary>
    UnexpectedEnd = 1,

    /// <summary>A byte that cannot start or continue the expected token, including a mismatched or missing delimiter.</summary>
    UnexpectedByte = 2,

    /// <summary>An unescaped byte below 0x20 inside a string. The offset is that byte.</summary>
    ControlCharacterInString = 3,

    /// <summary>A backslash followed by a byte that is not an escape letter, or a <c>\u</c> with a non-hex digit. The offset is the offending byte after the backslash.</summary>
    InvalidEscape = 4,

    /// <summary>A number that breaks the RFC 8259 grammar or runs into a byte that is not a delimiter. The offset is that byte.</summary>
    InvalidNumber = 5,

    /// <summary>A byte that differs from <c>true</c>, <c>false</c> or <c>null</c>. The offset is the first differing byte.</summary>
    InvalidLiteral = 6,

    /// <summary>A <c>{</c> or <c>[</c> that would nest deeper than <see cref="JsonTokenizer.MaxDepth"/>. The offset is that byte.</summary>
    DepthExceeded = 7,

    /// <summary>The constructor got a base offset or depth bias out of range. The reader reads nothing, and the offset is 0.</summary>
    InvalidArgument = 8,
}
