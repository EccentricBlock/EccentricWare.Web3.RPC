using System.Buffers;
using System.Runtime.CompilerServices;

namespace EccentricWare.Web3.RPC.Parsing;

/// <summary>
/// The library's non-throwing RFC 8259 tokeniser over one contiguous UTF-8 buffer (R1 option B, §20 DR5). Every read
/// site uses it: the envelope walk, deferred <c>params</c>, nested typed data and response views (G5, §6.1).
/// </summary>
/// <remarks>
/// <para>
/// It validates every byte it passes over: structure, string escapes (including <c>\u</c> hex digits), unescaped control
/// characters, the number grammar, the three literals, and only the four whitespace bytes. It accepts no comments,
/// trailing commas or other extensions. It stops when the root value closes; the caller scans the bytes after
/// <see cref="BytesConsumed"/> itself (F3, I3). It never throws on input and allocates nothing.
/// </para>
/// <para>
/// It does not validate UTF-8; the caller runs <c>Utf8.IsValid</c> first (F1, I1). Invalid UTF-8 cannot make it
/// misbehave: bytes at or above 0x80 pass through inside strings and are an <see cref="JsonTokenizerError.UnexpectedByte"/>
/// anywhere else.
/// </para>
/// <para>
/// Token semantics follow <c>Utf8JsonReader</c> with default options and <c>isFinalBlock: true</c>, so the differential
/// tests can compare the two token by token: <see cref="CurrentDepth"/> is the depth before a Start token and after an
/// End token (the root container has depth 0, F31); a property name consumes its colon; a number must be followed by
/// <c>, } ] /</c> or whitespace, or end the input at the root.
/// </para>
/// <para>
/// One consequence for callers: bytes straight after a root number are judged here (<c>1x</c> is
/// <see cref="JsonTokenizerError.InvalidNumber"/> at the <c>x</c>), while bytes after any other root value are left to
/// the trailing scan (<c>truex</c> and <c>"a"x</c> complete, and the scan finds the <c>x</c>). The reader splits them
/// the same way.
/// </para>
/// <para>
/// Depth stack: one bit per open container (1 = object). Depths 0 to 63 live in an inline <see cref="ulong"/>, which
/// covers the request limit (32) and the default response limit (64) with no setup. A caller that raises the limit
/// towards <see cref="MaxDepthCeiling"/> passes <see cref="DepthScratchLength"/> extra words (504 bytes at 4,096), from
/// <c>stackalloc</c> or pooled per-reader scratch. The tokeniser never zeroes the scratch, because it writes each bit
/// on the Start token before any read. A sub-range reader therefore costs nothing to construct, and the stack never
/// allocates.
/// </para>
/// <para>
/// Scratch sharing rule: two readers that are live at the same time must never share deep scratch. A reader is live
/// from construction until its last <see cref="Read"/>. This covers a nested sub-range reader running while an outer
/// reader is open, and a copy of this struct: passing a reader by value forks its position but not its scratch, so the
/// two copies then write the same words. One reader overwriting the other's object/array bits makes it accept
/// malformed JSON (reproduced in review). Pass readers by <see langword="ref"/>, and give every concurrent reader its own
/// scratch.
/// </para>
/// <para>
/// Sub-ranges (F31): a reader over a slice of the unified space adds <c>baseOffset</c> to every reported offset and
/// <c>depthBias</c> to every reported depth. <see cref="MaxDepth"/> is absolute, so the limit counts the bias too.
/// An out-of-range <c>baseOffset</c> or <c>depthBias</c> fails closed: the reader starts in the
/// <see cref="JsonTokenizerError.InvalidArgument"/> state at offset 0, so no reported offset can be negative or wrap.
/// </para>
/// </remarks>
internal ref struct JsonTokenizer
{
    /// <summary>The highest depth limit a caller can set (§6.2 <c>MaxDepthCeiling</c>).</summary>
    internal const int MaxDepthCeiling = 4096;

    /// <summary>The depth the inline stack word covers.</summary>
    internal const int InlineDepth = 64;

    // Bytes that end the vectorised scan inside a string: the quote, the backslash and every control character.
    private static readonly SearchValues<byte> StringStops = SearchValues.Create(
    [
        0x00, 0x01, 0x02, 0x03, 0x04, 0x05, 0x06, 0x07, 0x08, 0x09, 0x0A, 0x0B, 0x0C, 0x0D, 0x0E, 0x0F,
        0x10, 0x11, 0x12, 0x13, 0x14, 0x15, 0x16, 0x17, 0x18, 0x19, 0x1A, 0x1B, 0x1C, 0x1D, 0x1E, 0x1F,
        (byte)'"', (byte)'\\',
    ]);

    private readonly ReadOnlySpan<byte> _json;
    private readonly Span<ulong> _deepStack;
    private readonly int _baseOffset;
    private readonly int _depthBias;
    private readonly int _maxDepth;
    private readonly int _localDepthLimit;

    private ulong _inlineStack;
    private int _pos;
    private int _depth;
    private Expect _expect;
    private bool _inObject;
    private bool _finished;

    private JsonTokenKind _kind;
    private bool _escaped;
    private int _tokenStart;
    private int _tokenDepth;
    private int _valueStart;
    private int _valueLength;
    private JsonTokenizerError _error;
    private int _errorOffset;

    /// <summary>Creates a tokeniser positioned before the first token.</summary>
    /// <param name="json">The bytes to read. Offsets inside it are local; reported offsets add <paramref name="baseOffset"/>.</param>
    /// <param name="maxDepth">
    /// The absolute nesting limit: a container that would make the biased depth exceed it gives
    /// <see cref="JsonTokenizerError.DepthExceeded"/>. Clamped to 0 to <see cref="MaxDepthCeiling"/>, and to what
    /// <paramref name="depthScratch"/> can hold, so a short scratch fails closed with an earlier depth error.
    /// </param>
    /// <param name="depthScratch">
    /// Extra stack words for depths above 64: <see cref="DepthScratchLength"/> of the limit. Empty is enough up to 64.
    /// Owned by this reader until it is done; never shared with another live reader.
    /// </param>
    /// <param name="baseOffset">
    /// The offset of <paramref name="json"/> in the unified space: zero or more, with <paramref name="baseOffset"/> + length
    /// within <see cref="int.MaxValue"/>. Outside that range the reader starts in the
    /// <see cref="JsonTokenizerError.InvalidArgument"/> state.
    /// </param>
    /// <param name="depthBias">
    /// The depth of the sub-range's root in the enclosing document: 0 to <see cref="MaxDepthCeiling"/>. Outside that range
    /// the reader starts in the <see cref="JsonTokenizerError.InvalidArgument"/> state.
    /// </param>
    public JsonTokenizer(ReadOnlySpan<byte> json, int maxDepth, Span<ulong> depthScratch = default, int baseOffset = 0, int depthBias = 0)
    {
        _json = json;
        _deepStack = depthScratch;
        _expect = Expect.Value;
        if (baseOffset < 0 || baseOffset > int.MaxValue - json.Length || (uint)depthBias > MaxDepthCeiling)
        {
            // Fail closed without throwing: base 0 and bias 0 keep every reported offset and depth non-negative.
            Fail(JsonTokenizerError.InvalidArgument, 0);
            return;
        }

        _baseOffset = baseOffset;
        _depthBias = depthBias;
        long capacity = InlineDepth + (64L * depthScratch.Length);
        _maxDepth = (int)Math.Min(Math.Clamp(maxDepth, 0, MaxDepthCeiling), _depthBias + capacity);
        _localDepthLimit = Math.Max(0, _maxDepth - _depthBias);
    }

    private enum Expect : byte
    {
        Value,
        ValueOrEndArray,
        NameOrEndObject,
        CommaOrEnd,
    }

    /// <summary>The bytes JSON treats as whitespace. The trailing-content scan (I3) uses the same set.</summary>
    internal static ReadOnlySpan<byte> Whitespace => " \t\r\n"u8;

    /// <summary>The current token's kind.</summary>
    public readonly JsonTokenKind TokenKind => _kind;

    /// <summary>The current token as a value kind: <see cref="RpcTokenKind.Object"/> and <see cref="RpcTokenKind.Array"/> for Start tokens, <see cref="RpcTokenKind.None"/> for End and name tokens.</summary>
    public readonly RpcTokenKind ValueKind => _kind <= JsonTokenKind.StartArray ? (RpcTokenKind)_kind : RpcTokenKind.None;

    /// <summary>The absolute offset of the token's first byte (the opening quote for strings and names).</summary>
    public readonly int TokenStart => _baseOffset + _tokenStart;

    /// <summary>
    /// String and name contents without the quotes and still escaped; number and literal bytes; the single byte of a
    /// Start or End token. It points into the buffer passed to the constructor.
    /// </summary>
    public readonly ReadOnlySpan<byte> ValueSpan => _json.Slice(_valueStart, _valueLength);

    /// <summary>Whether the string or name contains at least one backslash escape.</summary>
    public readonly bool ValueIsEscaped => _escaped;

    /// <summary>The token's depth plus the depth bias. The root container's Start and End tokens have depth 0 plus the bias.</summary>
    public readonly int CurrentDepth => _depthBias + _tokenDepth;

    /// <summary>
    /// Bytes of the local buffer read so far, through the end of the current token (a name includes its colon).
    /// Local, like the reader's: after the root closes, <c>json[BytesConsumed..]</c> is the trailing region.
    /// </summary>
    public readonly int BytesConsumed => _pos;

    /// <summary>The offset added to every reported offset.</summary>
    public readonly int BaseOffset => _baseOffset;

    /// <summary>The depth added to every reported depth.</summary>
    public readonly int DepthBias => _depthBias;

    /// <summary>The effective absolute depth limit after clamping.</summary>
    public readonly int MaxDepth => _maxDepth;

    /// <summary>Why reading stopped early, or <see cref="JsonTokenizerError.None"/>.</summary>
    public readonly JsonTokenizerError Error => _error;

    /// <summary>The absolute offset of the first offending byte (the end of the input for <see cref="JsonTokenizerError.UnexpectedEnd"/>), or -1 when there is no error.</summary>
    public readonly int ErrorOffset => _error == JsonTokenizerError.None ? -1 : _baseOffset + _errorOffset;

    /// <summary>Whether reading stopped on an error.</summary>
    public readonly bool HasError => _error != JsonTokenizerError.None;

    /// <summary>Whether the root value has closed without error.</summary>
    public readonly bool IsComplete => _finished && _error == JsonTokenizerError.None;

    /// <summary>
    /// The number of scratch words a caller passes for a depth limit of <paramref name="maxDepth"/>: 0 up to 64, and 63
    /// (504 bytes) at <see cref="MaxDepthCeiling"/>.
    /// </summary>
    /// <param name="maxDepth">The local depth the reader must support (the limit minus any depth bias is enough).</param>
    /// <returns>The scratch length in <see cref="ulong"/> words.</returns>
    public static int DepthScratchLength(int maxDepth) => Math.Max(0, (Math.Clamp(maxDepth, 0, MaxDepthCeiling) - 1) >> 6);

    /// <summary>Advances to the next token.</summary>
    /// <returns>
    /// <see langword="true"/> with a new token; <see langword="false"/> after the root value has closed
    /// (<see cref="IsComplete"/>) or on the first error (<see cref="HasError"/>). Later calls keep returning <see langword="false"/>.
    /// After an error, <see cref="TokenKind"/> is <see cref="JsonTokenKind.None"/> and only <see cref="Error"/>,
    /// <see cref="ErrorOffset"/> and <see cref="BytesConsumed"/> (the end of the last good token) are meaningful.
    /// </returns>
    public bool Read()
    {
        if (_finished)
        {
            return false;
        }

        ReadOnlySpan<byte> json = _json;
        int pos = SkipWhitespace(json, _pos);
        if (pos >= json.Length)
        {
            return Fail(JsonTokenizerError.UnexpectedEnd, json.Length);
        }

        byte b = json[pos];
        switch (_expect)
        {
            case Expect.Value:
                return ReadValue(pos);

            case Expect.ValueOrEndArray:
                return b == ']' ? EndContainer(pos, JsonTokenKind.EndArray) : ReadValue(pos);

            case Expect.NameOrEndObject:
                if (b == '}')
                {
                    return EndContainer(pos, JsonTokenKind.EndObject);
                }

                return b == '"' ? ReadPropertyName(pos) : Fail(JsonTokenizerError.UnexpectedByte, pos);

            default:
                if (b == ',')
                {
                    pos = SkipWhitespace(json, pos + 1);
                    if (!_inObject)
                    {
                        return ReadValue(pos);
                    }

                    if (pos >= json.Length)
                    {
                        return Fail(JsonTokenizerError.UnexpectedEnd, json.Length);
                    }

                    // A '}' here is a trailing comma.
                    return json[pos] == '"' ? ReadPropertyName(pos) : Fail(JsonTokenizerError.UnexpectedByte, pos);
                }

                if (_inObject)
                {
                    return b == '}' ? EndContainer(pos, JsonTokenKind.EndObject) : Fail(JsonTokenizerError.UnexpectedByte, pos);
                }

                return b == ']' ? EndContainer(pos, JsonTokenKind.EndArray) : Fail(JsonTokenizerError.UnexpectedByte, pos);
        }
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static int SkipWhitespace(ReadOnlySpan<byte> json, int pos)
    {
        while (pos < json.Length)
        {
            byte b = json[pos];
            if (b != ' ' && b != '\n' && b != '\r' && b != '\t')
            {
                break;
            }

            pos++;
        }

        return pos;
    }

    private bool ReadValue(int pos)
    {
        ReadOnlySpan<byte> json = _json;
        if (pos >= json.Length)
        {
            return Fail(JsonTokenizerError.UnexpectedEnd, json.Length);
        }

        _tokenStart = pos;
        _tokenDepth = _depth;
        _escaped = false;
        switch (json[pos])
        {
            case (byte)'"':
                if (!ScanString(pos, out int stringEnd))
                {
                    return false;
                }

                _kind = JsonTokenKind.String;
                return EndValue(stringEnd);
            case (byte)'{':
                return StartContainer(pos, isObject: true);
            case (byte)'[':
                return StartContainer(pos, isObject: false);
            case (byte)'t':
                return ReadLiteral(pos, "true"u8, JsonTokenKind.True);
            case (byte)'f':
                return ReadLiteral(pos, "false"u8, JsonTokenKind.False);
            case (byte)'n':
                return ReadLiteral(pos, "null"u8, JsonTokenKind.Null);
            case (byte)'-' or >= (byte)'0' and <= (byte)'9':
                return ReadNumber(pos);
            default:
                return Fail(JsonTokenizerError.UnexpectedByte, pos);
        }
    }

    private bool StartContainer(int pos, bool isObject)
    {
        int depth = _depth;
        if (depth >= _localDepthLimit)
        {
            return Fail(JsonTokenizerError.DepthExceeded, pos);
        }

        if (depth < InlineDepth)
        {
            ulong mask = 1UL << depth;
            _inlineStack = isObject ? _inlineStack | mask : _inlineStack & ~mask;
        }
        else
        {
            SetDeepBit(depth, isObject);
        }

        _depth = depth + 1;
        _inObject = isObject;
        _kind = isObject ? JsonTokenKind.StartObject : JsonTokenKind.StartArray;
        _valueStart = pos;
        _valueLength = 1;
        _pos = pos + 1;
        _expect = isObject ? Expect.NameOrEndObject : Expect.ValueOrEndArray;
        return true;
    }

    private bool EndContainer(int pos, JsonTokenKind kind)
    {
        int depth = _depth - 1;
        _depth = depth;
        if (depth > 0)
        {
            int parent = depth - 1;
            _inObject = parent < InlineDepth ? ((_inlineStack >> parent) & 1) != 0 : GetDeepBit(parent);
        }

        _kind = kind;
        _tokenStart = pos;
        _tokenDepth = depth;
        _valueStart = pos;
        _valueLength = 1;
        _escaped = false;
        return EndValue(pos + 1);
    }

    // Kept out of line: depths above 64 are rare, and the inline path stays small.
    [MethodImpl(MethodImplOptions.NoInlining)]
    private readonly void SetDeepBit(int depth, bool isObject)
    {
        ref ulong word = ref _deepStack[(depth >> 6) - 1];
        ulong mask = 1UL << (depth & 63);
        word = isObject ? word | mask : word & ~mask;
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private readonly bool GetDeepBit(int depth) => ((_deepStack[(depth >> 6) - 1] >> (depth & 63)) & 1) != 0;

    // Shared tail for every completed value: closing the root ends the read.
    private bool EndValue(int end)
    {
        _pos = end;
        if (_depth == 0)
        {
            _finished = true;
        }
        else
        {
            _expect = Expect.CommaOrEnd;
        }

        return true;
    }

    private bool ReadPropertyName(int pos)
    {
        _tokenStart = pos;
        _tokenDepth = _depth;
        if (!ScanString(pos, out int end))
        {
            return false;
        }

        ReadOnlySpan<byte> json = _json;
        end = SkipWhitespace(json, end);
        if (end >= json.Length)
        {
            return Fail(JsonTokenizerError.UnexpectedEnd, json.Length);
        }

        if (json[end] != ':')
        {
            return Fail(JsonTokenizerError.UnexpectedByte, end);
        }

        _kind = JsonTokenKind.PropertyName;
        _pos = end + 1;
        _expect = Expect.Value;
        return true;
    }

    // pos is the opening quote. On success, end is the offset after the closing quote, and the value fields are set.
    private bool ScanString(int pos, out int end)
    {
        ReadOnlySpan<byte> json = _json;
        int start = pos + 1;
        int i = start;
        bool escaped = false;
        end = 0;
        while (true)
        {
            int next = json.Slice(i).IndexOfAny(StringStops);
            if (next < 0)
            {
                return Fail(JsonTokenizerError.UnexpectedEnd, json.Length);
            }

            i += next;
            byte c = json[i];
            if (c == '"')
            {
                break;
            }

            if (c != '\\')
            {
                return Fail(JsonTokenizerError.ControlCharacterInString, i);
            }

            escaped = true;
            if (i + 1 >= json.Length)
            {
                return Fail(JsonTokenizerError.UnexpectedEnd, json.Length);
            }

            switch (json[i + 1])
            {
                case (byte)'"' or (byte)'\\' or (byte)'/' or (byte)'b' or (byte)'f' or (byte)'n' or (byte)'r' or (byte)'t':
                    i += 2;
                    break;
                case (byte)'u':
                    // Bounded by the bytes left, so no index arithmetic can overflow near int.MaxValue.
                    int hexStart = i + 2;
                    int available = Math.Min(4, json.Length - hexStart);
                    for (int h = 0; h < available; h++)
                    {
                        if (!char.IsAsciiHexDigit((char)json[hexStart + h]))
                        {
                            return Fail(JsonTokenizerError.InvalidEscape, hexStart + h);
                        }
                    }

                    if (available < 4)
                    {
                        return Fail(JsonTokenizerError.UnexpectedEnd, json.Length);
                    }

                    i = hexStart + 4;
                    break;
                default:
                    return Fail(JsonTokenizerError.InvalidEscape, i + 1);
            }
        }

        _valueStart = start;
        _valueLength = i - start;
        _escaped = escaped;
        end = i + 1;
        return true;
    }

    private bool ReadLiteral(int pos, ReadOnlySpan<byte> literal, JsonTokenKind kind)
    {
        ReadOnlySpan<byte> rest = _json.Slice(pos);
        if (!rest.StartsWith(literal))
        {
            // The first differing byte, or the end of the input for a prefix such as "tru".
            int common = rest.CommonPrefixLength(literal);
            return Fail(common == rest.Length ? JsonTokenizerError.UnexpectedEnd : JsonTokenizerError.InvalidLiteral, pos + common);
        }

        _kind = kind;
        _valueStart = pos;
        _valueLength = literal.Length;
        return EndValue(pos + literal.Length);
    }

    // -?(0|[1-9][0-9]*)(\.[0-9]+)?([eE][+-]?[0-9]+)? followed by a delimiter, or the end of the input at the root.
    private bool ReadNumber(int pos)
    {
        ReadOnlySpan<byte> json = _json;
        int i = pos;
        if (json[i] == '-')
        {
            i++;
            if (i >= json.Length)
            {
                return Fail(JsonTokenizerError.UnexpectedEnd, json.Length);
            }
        }

        if (json[i] == '0')
        {
            i++;
        }
        else if (IsDigit(json[i]))
        {
            i = SkipDigits(json, i + 1);
        }
        else
        {
            return Fail(JsonTokenizerError.InvalidNumber, i);
        }

        if (i < json.Length && json[i] == '.')
        {
            i++;
            if (i >= json.Length)
            {
                return Fail(JsonTokenizerError.UnexpectedEnd, json.Length);
            }

            if (!IsDigit(json[i]))
            {
                return Fail(JsonTokenizerError.InvalidNumber, i);
            }

            i = SkipDigits(json, i + 1);
        }

        if (i < json.Length && (json[i] | 0x20) == 'e')
        {
            i++;
            if (i < json.Length && (json[i] == '+' || json[i] == '-'))
            {
                i++;
            }

            if (i >= json.Length)
            {
                return Fail(JsonTokenizerError.UnexpectedEnd, json.Length);
            }

            if (!IsDigit(json[i]))
            {
                return Fail(JsonTokenizerError.InvalidNumber, i);
            }

            i = SkipDigits(json, i + 1);
        }

        if (i >= json.Length)
        {
            // Inside a container the reader fails on the number itself, not on the missing closer after it.
            if (_depth > 0)
            {
                return Fail(JsonTokenizerError.UnexpectedEnd, json.Length);
            }
        }
        else
        {
            // The reader's delimiter set includes '/', the start of a comment; the next Read then rejects it.
            byte d = json[i];
            if (d != ',' && d != '}' && d != ']' && d != ' ' && d != '\n' && d != '\r' && d != '\t' && d != '/')
            {
                return Fail(JsonTokenizerError.InvalidNumber, i);
            }
        }

        _kind = JsonTokenKind.Number;
        _valueStart = pos;
        _valueLength = i - pos;
        return EndValue(i);
    }

    private static bool IsDigit(byte b) => (uint)(b - '0') <= 9;

    private static int SkipDigits(ReadOnlySpan<byte> json, int i)
    {
        while (i < json.Length && IsDigit(json[i]))
        {
            i++;
        }

        return i;
    }

    private bool Fail(JsonTokenizerError error, int localOffset)
    {
        _error = error;
        _errorOffset = localOffset;
        _kind = JsonTokenKind.None;
        _finished = true;
        return false;
    }
}
