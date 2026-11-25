using System.Buffers;

namespace EccentricWare.Web3.RPC.Writing;

/// <summary>
/// Writes one JSON-RPC error response object, such as the single error for <c>InvalidJson</c> or an empty batch (§6.7):
/// <c>{"jsonrpc":"2.0","id":…,"error":{"code":…,"message":"…"}}</c>, with no whitespace.
/// </summary>
/// <remarks>
/// <para>
/// The writer takes one call. Every later call, and every call on a <see langword="default"/> writer, returns
/// <see cref="RpcWriteStatus.InvalidState"/> (§11.1).
/// </para>
/// <para>
/// When the output is a <see cref="Buffers.PooledBufferWriter"/>, a budget refusal returns
/// <see cref="RpcWriteStatus.ResourceExhausted"/>. Any other <see cref="IBufferWriter{T}"/> is used through
/// <see cref="IBufferWriter{T}.GetSpan"/>, and its exceptions propagate. A failed call writes nothing.
/// </para>
/// <para>
/// The writer is a mutable struct: pass it by <see langword="ref"/>. A copy keeps its own state, so writing through both
/// would put two objects in the output, and each call would still return <see cref="RpcWriteStatus.Success"/>.
/// </para>
/// </remarks>
public ref struct RpcErrorWriter
{
    private readonly IBufferWriter<byte>? _output;
    private bool _used;

    /// <summary>Creates a writer over <paramref name="output"/>.</summary>
    /// <param name="output">The destination for the UTF-8 bytes.</param>
    /// <exception cref="ArgumentNullException"><paramref name="output"/> is <see langword="null"/>.</exception>
    public RpcErrorWriter(IBufferWriter<byte> output)
    {
        ArgumentNullException.ThrowIfNull(output);
        _output = output;
    }

    /// <summary>Writes the error object.</summary>
    /// <param name="idToken">
    /// The raw id token, written byte for byte (§7.3): a JSON string with its quotes, a JSON number or <c>null</c>. Empty
    /// means no id is exposed, written as <c>null</c>.
    /// </param>
    /// <param name="code">The error code, for example from <see cref="RpcErrorMapping.GetCode(RpcParseStatus)"/>.</param>
    /// <param name="messageUtf8">The message as unescaped UTF-8. The writer escapes it.</param>
    /// <returns>
    /// <see cref="RpcWriteStatus.Success"/>; <see cref="RpcWriteStatus.InvalidArgument"/> when the id token is not a JSON
    /// string, number or <c>null</c>, or the message is not valid UTF-8; <see cref="RpcWriteStatus.ResourceExhausted"/>
    /// when the output refuses the space; <see cref="RpcWriteStatus.InvalidState"/> on a used or default writer.
    /// </returns>
    /// <exception cref="ObjectDisposedException">The output is a disposed <see cref="Buffers.PooledBufferWriter"/>.</exception>
    public RpcWriteStatus TryWriteError(ReadOnlySpan<byte> idToken, int code, ReadOnlySpan<byte> messageUtf8)
    {
        if (_output is null || _used)
        {
            return RpcWriteStatus.InvalidState;
        }

        _used = true;
        return RpcJsonOutput.TryWriteError(_output, prefix: 0, reserve: 0, idToken, code, messageUtf8);
    }
}
