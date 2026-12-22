using System.Text.Unicode;
using EccentricWare.Web3.RPC.Parsing;

namespace EccentricWare.Web3.RPC;

/// <summary>
/// RFC 8259 grammar pieces shared by the tokeniser, the batch id check, the unescaper, the writers and the event hub, so
/// each rule is written once. It lives in the root namespace so the writers use it without depending on Parsing.
/// </summary>
internal static class JsonGrammar
{
    /// <summary>Lowercase hexadecimal digits, indexed by value.</summary>
    internal static ReadOnlySpan<byte> HexDigits => "0123456789abcdef"u8;

    internal static bool IsDigit(byte b) => (uint)(b - '0') <= 9;

    /// <summary>The value of an ASCII hexadecimal digit of either case.</summary>
    /// <returns>0 to 15, or -1 when <paramref name="b"/> is not a hexadecimal digit.</returns>
    internal static int HexValue(byte b)
    {
        if (IsDigit(b))
        {
            return b - '0';
        }

        uint letter = (uint)((b | 0x20) - 'a');
        return letter <= 5 ? (int)letter + 10 : -1;
    }

    /// <summary>The index of the first non-digit at or after <paramref name="i"/>.</summary>
    internal static int SkipDigits(ReadOnlySpan<byte> json, int i)
    {
        while (i < json.Length && IsDigit(json[i]))
        {
            i++;
        }

        return i;
    }

    /// <summary>
    /// Scans an RFC 8259 number, <c>-?(0|[1-9][0-9]*)(\.[0-9]+)?([eE][+-]?[0-9]+)?</c>, from <paramref name="start"/>.
    /// What follows the number is the caller's to judge.
    /// </summary>
    /// <param name="json">The bytes.</param>
    /// <param name="start">The number's first byte.</param>
    /// <param name="number">The number's parts on success; <c>default</c> otherwise.</param>
    /// <returns>
    /// The offset after the number, or the bitwise complement of the offset where the grammar breaks. That offset is
    /// <c>json.Length</c> when the input ends inside the number.
    /// </returns>
    internal static int ScanNumber(ReadOnlySpan<byte> json, int start, out JsonNumber number)
    {
        number = default;
        int i = start;
        bool negative = i < json.Length && json[i] == '-';
        if (negative)
        {
            i++;
        }

        if (i >= json.Length)
        {
            return ~i;
        }

        int integerStart = i;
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
            return ~i;
        }

        ReadOnlySpan<byte> integer = json[integerStart..i];
        ReadOnlySpan<byte> fraction = default;
        if (i < json.Length && json[i] == '.')
        {
            int fractionStart = ++i;
            if (i >= json.Length || !IsDigit(json[i]))
            {
                return ~i;
            }

            i = SkipDigits(json, i + 1);
            fraction = json[fractionStart..i];
        }

        bool exponentNegative = false;
        ReadOnlySpan<byte> exponent = default;
        if (i < json.Length && (json[i] | 0x20) == 'e')
        {
            i++;
            if (i < json.Length && json[i] is (byte)'+' or (byte)'-')
            {
                exponentNegative = json[i] == '-';
                i++;
            }

            int exponentStart = i;
            if (i >= json.Length || !IsDigit(json[i]))
            {
                return ~i;
            }

            i = SkipDigits(json, i + 1);
            exponent = json[exponentStart..i];
        }

        number = new JsonNumber(integer, fraction, exponent, negative, exponentNegative);
        return i;
    }

    /// <summary>
    /// Validates a raw id token (§7.3): empty (written as <c>null</c>), or exactly one string, number or <c>null</c> token
    /// of valid UTF-8 with nothing around it, as the tokeniser reads it.
    /// </summary>
    /// <remarks>
    /// A <c>\uXXXX</c> escape of a lone surrogate passes: RFC 8259 §7 allows it, and the token is echoed byte for byte.
    /// </remarks>
    internal static bool IsValidIdToken(ReadOnlySpan<byte> token)
    {
        if (token.IsEmpty)
        {
            return true;
        }

        // The tokeniser leaves UTF-8 to its caller.
        if (!Utf8.IsValid(token))
        {
            return false;
        }

        JsonTokenizer reader = new(token, maxDepth: 1);
        return reader.Read()
            && reader.TokenKind is JsonTokenKind.String or JsonTokenKind.Number or JsonTokenKind.Null
            && reader.TokenStart == 0
            && reader.BytesConsumed == token.Length;
    }
}

/// <summary>The parts of a number scanned by <see cref="JsonGrammar.ScanNumber"/>.</summary>
/// <param name="Integer">The integer digits.</param>
/// <param name="Fraction">The digits after the point; empty without one.</param>
/// <param name="Exponent">The exponent digits, without sign; empty without an exponent.</param>
/// <param name="Negative">Whether the number starts with <c>-</c>.</param>
/// <param name="ExponentNegative">Whether the exponent has a <c>-</c> sign.</param>
internal readonly ref struct JsonNumber(
    ReadOnlySpan<byte> Integer,
    ReadOnlySpan<byte> Fraction,
    ReadOnlySpan<byte> Exponent,
    bool Negative,
    bool ExponentNegative)
{
    public ReadOnlySpan<byte> Integer { get; } = Integer;

    public ReadOnlySpan<byte> Fraction { get; } = Fraction;

    public ReadOnlySpan<byte> Exponent { get; } = Exponent;

    public bool Negative { get; } = Negative;

    public bool ExponentNegative { get; } = ExponentNegative;
}
