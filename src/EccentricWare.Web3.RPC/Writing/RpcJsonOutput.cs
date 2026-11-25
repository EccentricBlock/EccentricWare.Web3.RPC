using System.Buffers;
using System.Buffers.Text;
using System.Text.Unicode;
using EccentricWare.Web3.RPC.Buffers;

namespace EccentricWare.Web3.RPC.Writing;

/// <summary>
/// Shared byte-level helpers for the writers: output reservation with a failure channel, id-token validation, JSON
/// string escaping and the error-object encoding. Nothing here throws on input or allocates.
/// </summary>
internal static class RpcJsonOutput
{
    /// <summary>The longest <see cref="int"/> in decimal: <c>-2147483648</c>.</summary>
    private const int MaxInt32Digits = 11;

    private static ReadOnlySpan<byte> ErrorHead => "{\"jsonrpc\":\"2.0\",\"id\":"u8;

    private static ReadOnlySpan<byte> ErrorCode => ",\"error\":{\"code\":"u8;

    private static ReadOnlySpan<byte> ErrorMessage => ",\"message\":\""u8;

    private static ReadOnlySpan<byte> ErrorTail => "\"}}"u8;

    private static ReadOnlySpan<byte> HexDigits => "0123456789abcdef"u8;

    /// <summary>
    /// Returns a span of at least <paramref name="length"/> bytes. A <see cref="PooledBufferWriter"/> goes through its
    /// budget-checked path (§5.5); any other writer through <see cref="IBufferWriter{T}.GetSpan"/>, whose exceptions
    /// propagate because the caller chose that writer.
    /// </summary>
    /// <returns><see langword="false"/> when the budget refuses the space or the writer returns a short span.</returns>
    internal static bool TryGetSpan(IBufferWriter<byte> output, int length, out Span<byte> span)
    {
        if (output is PooledBufferWriter pooled)
        {
            return pooled.TryGetSpan(length, out span);
        }

        span = output.GetSpan(length);
        if (span.Length < length)
        {
            // The writer broke the IBufferWriter contract; refuse rather than write out of range.
            span = default;
            return false;
        }

        return true;
    }

    /// <summary>
    /// Validates a raw id token (§7.3): empty (written as <c>null</c>), the literal <c>null</c>, an RFC 8259 number, or an
    /// RFC 8259 string of valid UTF-8. No whitespace is allowed around the token.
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

        byte first = token[0];
        if (first == (byte)'"')
        {
            return IsValidJsonString(token);
        }

        if (first == (byte)'-' || IsDigit(first))
        {
            return IsValidJsonNumber(token);
        }

        return token.SequenceEqual("null"u8);
    }

    /// <summary>
    /// Writes one error object, preceded by <paramref name="prefix"/> when it is not 0, with a single reservation. On any
    /// failure the output is unchanged. The reservation is <paramref name="reserve"/> bytes larger than the entry, so that
    /// many bytes stay free after it: the batch writer uses 1 so its closing <c>]</c> never grows a pooled buffer.
    /// </summary>
    internal static RpcWriteStatus TryWriteError(IBufferWriter<byte> output, byte prefix, int reserve, ReadOnlySpan<byte> idToken, int code, ReadOnlySpan<byte> messageUtf8)
    {
        if (!IsValidIdToken(idToken) || !Utf8.IsValid(messageUtf8))
        {
            return RpcWriteStatus.InvalidArgument;
        }

        ReadOnlySpan<byte> id = idToken.IsEmpty ? "null"u8 : idToken;
        Span<byte> digits = stackalloc byte[MaxInt32Digits];
        Utf8Formatter.TryFormat(code, digits, out int digitCount);
        digits = digits[..digitCount];

        long total = (prefix == 0 ? 0 : 1) + ErrorHead.Length + id.Length + ErrorCode.Length + digitCount
            + ErrorMessage.Length + GetEscapedLength(messageUtf8) + ErrorTail.Length;
        if (total > int.MaxValue - reserve)
        {
            return RpcWriteStatus.InvalidArgument;
        }

        if (!TryGetSpan(output, (int)total + reserve, out Span<byte> span))
        {
            return RpcWriteStatus.ResourceExhausted;
        }

        int position = 0;
        if (prefix != 0)
        {
            span[position++] = prefix;
        }

        position += Append(span[position..], ErrorHead);
        position += Append(span[position..], id);
        position += Append(span[position..], ErrorCode);
        position += Append(span[position..], digits);
        position += Append(span[position..], ErrorMessage);
        position += WriteEscaped(messageUtf8, span[position..]);
        position += Append(span[position..], ErrorTail);
        output.Advance(position);
        return RpcWriteStatus.Success;
    }

    /// <summary>Writes one byte.</summary>
    internal static RpcWriteStatus TryWriteByte(IBufferWriter<byte> output, byte value)
    {
        if (!TryGetSpan(output, 1, out Span<byte> span))
        {
            return RpcWriteStatus.ResourceExhausted;
        }

        span[0] = value;
        output.Advance(1);
        return RpcWriteStatus.Success;
    }

    /// <summary>The length of <paramref name="utf8"/> once escaped as JSON string content.</summary>
    internal static long GetEscapedLength(ReadOnlySpan<byte> utf8)
    {
        long length = utf8.Length;
        foreach (byte b in utf8)
        {
            if (b == (byte)'"' || b == (byte)'\\')
            {
                length += 1;
            }
            else if (b < 0x20)
            {
                length += 5;
            }
        }

        return length;
    }

    /// <summary>
    /// Escapes <paramref name="utf8"/> as JSON string content: <c>"</c> and <c>\</c> get a backslash, and control
    /// characters become six-byte <c>\u00XX</c> escapes. Other bytes, including multi-byte UTF-8, are copied.
    /// </summary>
    /// <returns>The bytes written, equal to <see cref="GetEscapedLength"/>.</returns>
    internal static int WriteEscaped(ReadOnlySpan<byte> utf8, Span<byte> destination)
    {
        int position = 0;
        foreach (byte b in utf8)
        {
            if (b == (byte)'"' || b == (byte)'\\')
            {
                destination[position++] = (byte)'\\';
                destination[position++] = b;
            }
            else if (b < 0x20)
            {
                destination[position++] = (byte)'\\';
                destination[position++] = (byte)'u';
                destination[position++] = (byte)'0';
                destination[position++] = (byte)'0';
                destination[position++] = HexDigits[b >> 4];
                destination[position++] = HexDigits[b & 0xF];
            }
            else
            {
                destination[position++] = b;
            }
        }

        return position;
    }

    private static int Append(Span<byte> destination, ReadOnlySpan<byte> bytes)
    {
        bytes.CopyTo(destination);
        return bytes.Length;
    }

    private static bool IsDigit(byte b) => (uint)(b - '0') <= 9;

    private static bool IsHexDigit(byte b) => IsDigit(b) || (uint)((b | 0x20) - 'a') <= 5;

    /// <summary>RFC 8259 §6: <c>-? (0 | [1-9][0-9]*) (. [0-9]+)? ([eE] [+-]? [0-9]+)?</c>.</summary>
    private static bool IsValidJsonNumber(ReadOnlySpan<byte> token)
    {
        int i = 0;
        if (token[i] == (byte)'-')
        {
            i++;
        }

        if (i == token.Length)
        {
            return false;
        }

        if (token[i] == (byte)'0')
        {
            i++;
        }
        else if (IsDigit(token[i]))
        {
            i = SkipDigits(token, i + 1);
        }
        else
        {
            return false;
        }

        if (i < token.Length && token[i] == (byte)'.')
        {
            int start = i + 1;
            i = SkipDigits(token, start);
            if (i == start)
            {
                return false;
            }
        }

        if (i < token.Length && (token[i] | 0x20) == (byte)'e')
        {
            i++;
            if (i < token.Length && (token[i] == (byte)'+' || token[i] == (byte)'-'))
            {
                i++;
            }

            int start = i;
            i = SkipDigits(token, start);
            if (i == start)
            {
                return false;
            }
        }

        return i == token.Length;
    }

    private static int SkipDigits(ReadOnlySpan<byte> token, int i)
    {
        while (i < token.Length && IsDigit(token[i]))
        {
            i++;
        }

        return i;
    }

    /// <summary>RFC 8259 §7: quotes, no unescaped <c>"</c> or control character, valid escapes, valid UTF-8.</summary>
    private static bool IsValidJsonString(ReadOnlySpan<byte> token)
    {
        if (token.Length < 2 || token[^1] != (byte)'"')
        {
            return false;
        }

        ReadOnlySpan<byte> body = token[1..^1];
        if (!Utf8.IsValid(body))
        {
            return false;
        }

        for (int i = 0; i < body.Length; i++)
        {
            byte b = body[i];
            if (b < 0x20 || b == (byte)'"')
            {
                return false;
            }

            if (b != (byte)'\\')
            {
                continue;
            }

            if (++i == body.Length)
            {
                return false;
            }

            switch (body[i])
            {
                case (byte)'"' or (byte)'\\' or (byte)'/' or (byte)'b' or (byte)'f' or (byte)'n' or (byte)'r' or (byte)'t':
                    break;
                case (byte)'u':
                    if (i + 4 >= body.Length
                        || !IsHexDigit(body[i + 1]) || !IsHexDigit(body[i + 2]) || !IsHexDigit(body[i + 3]) || !IsHexDigit(body[i + 4]))
                    {
                        return false;
                    }

                    i += 4;
                    break;
                default:
                    return false;
            }
        }

        return true;
    }
}
