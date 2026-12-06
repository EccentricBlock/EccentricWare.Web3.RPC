using System.Buffers;
using System.Buffers.Text;
using System.Text.Unicode;
using EccentricWare.Web3.RPC.Buffers;

namespace EccentricWare.Web3.RPC.Writing;

/// <summary>
/// Shared byte-level helpers for the writers: output reservation with a failure channel, JSON string escaping and the
/// error-object encoding. Id tokens are validated by <see cref="JsonGrammar.IsValidIdToken"/>. Nothing here throws on
/// input or allocates.
/// </summary>
internal static class RpcJsonOutput
{
    /// <summary>The longest <see cref="int"/> in decimal: <c>-2147483648</c>.</summary>
    private const int MaxInt32Digits = 11;

    private static ReadOnlySpan<byte> ErrorHead => "{\"jsonrpc\":\"2.0\",\"id\":"u8;

    private static ReadOnlySpan<byte> ErrorCode => ",\"error\":{\"code\":"u8;

    private static ReadOnlySpan<byte> ErrorMessage => ",\"message\":\""u8;

    private static ReadOnlySpan<byte> ErrorTail => "\"}}"u8;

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
    /// Writes one error object, preceded by <paramref name="prefix"/> when it is not 0, with a single reservation. On any
    /// failure the output is unchanged. The reservation is <paramref name="reserve"/> bytes larger than the entry, so that
    /// many bytes stay free after it: the batch writer uses 1 so its closing <c>]</c> never grows a pooled buffer.
    /// </summary>
    internal static RpcWriteStatus WriteError(IBufferWriter<byte> output, byte prefix, int reserve, ReadOnlySpan<byte> idToken, int code, ReadOnlySpan<byte> messageUtf8)
    {
        if (!JsonGrammar.IsValidIdToken(idToken) || !Utf8.IsValid(messageUtf8))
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

    internal static RpcWriteStatus WriteByte(IBufferWriter<byte> output, byte value)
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
                destination[position++] = JsonGrammar.HexDigits[b >> 4];
                destination[position++] = JsonGrammar.HexDigits[b & 0xF];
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
}
