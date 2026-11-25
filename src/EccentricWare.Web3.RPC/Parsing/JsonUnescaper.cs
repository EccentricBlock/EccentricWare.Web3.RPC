using System.Diagnostics;

namespace EccentricWare.Web3.RPC.Parsing;

/// <summary>
/// Decodes the escapes in a JSON string token without throwing or allocating (§6.3).
/// <c>Utf8JsonReader.CopyString</c> throws on a lone surrogate and on a short destination (F4), so the parser uses this instead.
/// </summary>
internal static class JsonUnescaper
{
    /// <summary>
    /// Decodes <paramref name="source"/>, the bytes between a string token's quotes, into <paramref name="destination"/>.
    /// </summary>
    /// <remarks>
    /// <para>
    /// Decoding handles <c>\" \\ \/ \b \f \n \r \t</c> and <c>\uXXXX</c> with either hex case. A high surrogate escape
    /// must be followed at once by a low surrogate escape, and the pair decodes to one 4-byte UTF-8 sequence.
    /// A lone high, lone low or reversed surrogate gives <see cref="JsonUnescapeStatus.InvalidEscape"/>; the method never substitutes U+FFFD.
    /// </para>
    /// <para>
    /// Bytes outside escapes are copied unchanged. The tokeniser (I2) and the UTF-8 pass (I1) validate them before this runs.
    /// Decoded output is never longer than the source, so a destination of <c>source.Length</c> bytes always suffices.
    /// The method stops at the first failure in source order, so a short destination can report
    /// <see cref="JsonUnescapeStatus.DestinationTooSmall"/> before it reaches a later invalid escape.
    /// Nothing is written past the end of <paramref name="destination"/>.
    /// </para>
    /// <para>
    /// After a failure, <paramref name="destination"/> holds partial output. Do not read it.
    /// </para>
    /// <para>
    /// In-place decoding is supported: <paramref name="destination"/> may start at the same address as <paramref name="source"/>.
    /// The write position never passes the read position, and each escape is read whole before its bytes are written.
    /// A failure then leaves the source partly overwritten. Any other overlap is not supported, and Debug builds assert against it.
    /// </para>
    /// </remarks>
    /// <param name="source">The raw string content, without the quotes.</param>
    /// <param name="destination">Receives the decoded UTF-8 bytes.</param>
    /// <param name="written">The number of decoded bytes on success; 0 otherwise.</param>
    public static JsonUnescapeStatus Unescape(ReadOnlySpan<byte> source, Span<byte> destination, out int written)
    {
        Debug.Assert(
            !source.Overlaps(destination, out int overlapOffset) || overlapOffset == 0,
            "Only in-place decoding (same start) may overlap.");
        written = 0;
        int read = 0;
        int write = 0;

        while (true)
        {
            int run = source[read..].IndexOf((byte)'\\');
            int copy = run < 0 ? source.Length - read : run;
            if (copy > destination.Length - write)
            {
                return JsonUnescapeStatus.DestinationTooSmall;
            }

            source.Slice(read, copy).CopyTo(destination[write..]);
            read += copy;
            write += copy;
            if (run < 0)
            {
                break;
            }

            // source[read] is the backslash.
            if (read + 1 >= source.Length)
            {
                return JsonUnescapeStatus.InvalidEscape;
            }

            byte escape = source[read + 1];
            read += 2;
            if (escape == (byte)'u')
            {
                if (!TryReadHex4(source, read, out uint codePoint))
                {
                    return JsonUnescapeStatus.InvalidEscape;
                }

                read += 4;
                if (codePoint - 0xD800u <= 0x3FFu)
                {
                    // High surrogate: only "\u" plus a low surrogate may follow.
                    if (read + 1 >= source.Length
                        || source[read] != (byte)'\\'
                        || source[read + 1] != (byte)'u'
                        || !TryReadHex4(source, read + 2, out uint low)
                        || low - 0xDC00u > 0x3FFu)
                    {
                        return JsonUnescapeStatus.InvalidEscape;
                    }

                    read += 6;
                    codePoint = 0x10000u + ((codePoint - 0xD800u) << 10) + (low - 0xDC00u);
                }
                else if (codePoint - 0xDC00u <= 0x3FFu)
                {
                    return JsonUnescapeStatus.InvalidEscape;
                }

                if (!TryWriteUtf8(codePoint, destination[write..], out int length))
                {
                    return JsonUnescapeStatus.DestinationTooSmall;
                }

                write += length;
                continue;
            }

            byte decoded;
            switch (escape)
            {
                case (byte)'"':
                case (byte)'\\':
                case (byte)'/':
                    decoded = escape;
                    break;
                case (byte)'b':
                    decoded = 0x08;
                    break;
                case (byte)'f':
                    decoded = 0x0C;
                    break;
                case (byte)'n':
                    decoded = 0x0A;
                    break;
                case (byte)'r':
                    decoded = 0x0D;
                    break;
                case (byte)'t':
                    decoded = 0x09;
                    break;
                default:
                    return JsonUnescapeStatus.InvalidEscape;
            }

            if (write >= destination.Length)
            {
                return JsonUnescapeStatus.DestinationTooSmall;
            }

            destination[write++] = decoded;
        }

        written = write;
        return JsonUnescapeStatus.Success;
    }

    /// <summary>
    /// Checks the escapes in <paramref name="source"/> without decoding them, for strings the walk interprets but does not
    /// keep, such as an <c>id</c> or a <c>jsonrpc</c> value (I8). The rules are those of <see cref="Unescape"/>.
    /// </summary>
    /// <param name="source">The raw string content, without the quotes. Any length; nothing is written.</param>
    /// <returns>
    /// <see cref="JsonUnescapeStatus.Success"/> exactly when <see cref="Unescape"/> succeeds with a destination of
    /// <c>source.Length</c> bytes; <see cref="JsonUnescapeStatus.InvalidEscape"/> otherwise.
    /// </returns>
    public static JsonUnescapeStatus Validate(ReadOnlySpan<byte> source)
    {
        int read = 0;
        while (true)
        {
            int run = source[read..].IndexOf((byte)'\\');
            if (run < 0)
            {
                return JsonUnescapeStatus.Success;
            }

            read += run;
            if (read + 1 >= source.Length)
            {
                return JsonUnescapeStatus.InvalidEscape;
            }

            byte escape = source[read + 1];
            read += 2;
            if (escape == (byte)'u')
            {
                if (!TryReadHex4(source, read, out uint codePoint))
                {
                    return JsonUnescapeStatus.InvalidEscape;
                }

                read += 4;
                if (codePoint - 0xD800u <= 0x3FFu)
                {
                    if (read + 1 >= source.Length
                        || source[read] != (byte)'\\'
                        || source[read + 1] != (byte)'u'
                        || !TryReadHex4(source, read + 2, out uint low)
                        || low - 0xDC00u > 0x3FFu)
                    {
                        return JsonUnescapeStatus.InvalidEscape;
                    }

                    read += 6;
                }
                else if (codePoint - 0xDC00u <= 0x3FFu)
                {
                    return JsonUnescapeStatus.InvalidEscape;
                }

                continue;
            }

            if (escape is not ((byte)'"' or (byte)'\\' or (byte)'/' or (byte)'b' or (byte)'f' or (byte)'n' or (byte)'r' or (byte)'t'))
            {
                return JsonUnescapeStatus.InvalidEscape;
            }
        }
    }

    private static bool TryReadHex4(ReadOnlySpan<byte> source, int start, out uint value)
    {
        value = 0;
        if (start > source.Length - 4)
        {
            return false;
        }

        for (int i = start; i < start + 4; i++)
        {
            uint b = source[i];
            uint digit;
            if (b - '0' <= 9)
            {
                digit = b - '0';
            }
            else if ((b | 0x20) - 'a' <= 5)
            {
                digit = (b | 0x20) - 'a' + 10;
            }
            else
            {
                return false;
            }

            value = (value << 4) | digit;
        }

        return true;
    }

    // Surrogates never reach here: the caller has rejected or combined them.
    private static bool TryWriteUtf8(uint codePoint, Span<byte> destination, out int length)
    {
        length = codePoint < 0x80 ? 1 : codePoint < 0x800 ? 2 : codePoint < 0x10000 ? 3 : 4;
        if (length > destination.Length)
        {
            return false;
        }

        switch (length)
        {
            case 1:
                destination[0] = (byte)codePoint;
                break;
            case 2:
                destination[0] = (byte)(0xC0 | (codePoint >> 6));
                destination[1] = (byte)(0x80 | (codePoint & 0x3F));
                break;
            case 3:
                destination[0] = (byte)(0xE0 | (codePoint >> 12));
                destination[1] = (byte)(0x80 | ((codePoint >> 6) & 0x3F));
                destination[2] = (byte)(0x80 | (codePoint & 0x3F));
                break;
            default:
                destination[0] = (byte)(0xF0 | (codePoint >> 18));
                destination[1] = (byte)(0x80 | ((codePoint >> 12) & 0x3F));
                destination[2] = (byte)(0x80 | ((codePoint >> 6) & 0x3F));
                destination[3] = (byte)(0x80 | (codePoint & 0x3F));
                break;
        }

        return true;
    }
}
