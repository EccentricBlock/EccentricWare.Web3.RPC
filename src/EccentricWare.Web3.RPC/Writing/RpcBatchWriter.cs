using System.Buffers;

namespace EccentricWare.Web3.RPC.Writing;

/// <summary>
/// Frames response entries (§6.7, §11.5). In batch mode it writes the <c>[</c> before the first entry, so a batch whose
/// entries are all omitted (only valid notifications) produces no body, and a batch with one entry is still an array.
/// In single mode it writes at most one object and no brackets.
/// </summary>
/// <remarks>
/// <para>
/// Write entries in request order and leave out valid notifications: the writer does not reorder or filter. Finish with
/// <see cref="TryComplete"/>, which closes the array and reports whether there is a body.
/// </para>
/// <para>
/// After any failure, including an exception from the output, the writer is faulted and every later call returns
/// <see cref="RpcWriteStatus.InvalidState"/>, as does every call on a <see langword="default"/> writer and every call
/// after <see cref="TryComplete"/> (§11.1). A failed call writes nothing, but entries written before it stay in the
/// output, so discard the output after a failure.
/// </para>
/// <para>
/// When the output is a <see cref="Buffers.PooledBufferWriter"/>, a budget refusal returns
/// <see cref="RpcWriteStatus.ResourceExhausted"/>. In batch mode each entry reserves one byte more than it writes, so
/// the closing <c>]</c> never needs a new rent and <see cref="TryComplete"/> cannot be refused on a pooled output.
/// Any other <see cref="IBufferWriter{T}"/> is used through <see cref="IBufferWriter{T}.GetSpan"/>, and its exceptions
/// propagate. It may still refuse the <c>]</c>, which leaves an unterminated array.
/// </para>
/// <para>
/// The writer is a mutable struct: pass it by <see langword="ref"/>. A copy keeps its own entry count and state, so
/// writing through both would frame the output twice.
/// </para>
/// </remarks>
public ref struct RpcBatchWriter
{
    private readonly IBufferWriter<byte>? _output;
    private readonly bool _isBatch;
    private int _count;
    private bool _closed;

    /// <summary>Creates a writer over <paramref name="output"/>.</summary>
    /// <param name="output">The destination for the UTF-8 bytes.</param>
    /// <param name="isBatch"><see langword="true"/> when the request was a JSON array, so the response is one too.</param>
    /// <exception cref="ArgumentNullException"><paramref name="output"/> is <see langword="null"/>.</exception>
    public RpcBatchWriter(IBufferWriter<byte> output, bool isBatch)
    {
        ArgumentNullException.ThrowIfNull(output);
        _output = output;
        _isBatch = isBatch;
    }

    /// <summary>Writes one error entry.</summary>
    /// <param name="idToken">
    /// The raw id token, written byte for byte (§7.3): a JSON string with its quotes, a JSON number or <c>null</c>. Empty
    /// means no id is exposed, written as <c>null</c>.
    /// </param>
    /// <param name="code">The error code.</param>
    /// <param name="messageUtf8">The message as unescaped UTF-8. The writer escapes it.</param>
    /// <returns>
    /// <see cref="RpcWriteStatus.Success"/>; <see cref="RpcWriteStatus.InvalidArgument"/> when the id token is not a JSON
    /// string, number or <c>null</c>, or the message is not valid UTF-8; <see cref="RpcWriteStatus.ResourceExhausted"/>
    /// when the output refuses the space; <see cref="RpcWriteStatus.InvalidState"/> when the writer is default, faulted or
    /// complete, or a single-mode writer already holds its one entry.
    /// </returns>
    /// <exception cref="ObjectDisposedException">The output is a disposed <see cref="Buffers.PooledBufferWriter"/>.</exception>
    public RpcWriteStatus TryWriteError(ReadOnlySpan<byte> idToken, int code, ReadOnlySpan<byte> messageUtf8)
    {
        if (_output is null || _closed || (!_isBatch && _count != 0))
        {
            _closed = true;
            return RpcWriteStatus.InvalidState;
        }

        byte prefix = !_isBatch ? (byte)0 : _count == 0 ? (byte)'[' : (byte)',';

        // Faulted until the write succeeds, so an exception from a foreign output also faults the writer (§11.1).
        _closed = true;
        RpcWriteStatus status = RpcJsonOutput.TryWriteError(_output, prefix, reserve: _isBatch ? 1 : 0, idToken, code, messageUtf8);
        if (status != RpcWriteStatus.Success)
        {
            return status;
        }

        _closed = false;
        _count++;
        return RpcWriteStatus.Success;
    }

    /// <summary>Closes the array, if there is one, and ends the writer.</summary>
    /// <param name="hasBody">
    /// <see langword="true"/> when the output holds a response body. <see langword="false"/> when no entry was written,
    /// for example because every message was a valid notification: send no body (§6.7).
    /// </param>
    /// <returns>
    /// <see cref="RpcWriteStatus.Success"/>; <see cref="RpcWriteStatus.ResourceExhausted"/> when a foreign output refuses
    /// the closing bracket (a pooled output always has room for it); <see cref="RpcWriteStatus.InvalidState"/> when the writer is default, faulted or complete.
    /// </returns>
    /// <exception cref="ObjectDisposedException">The output is a disposed <see cref="Buffers.PooledBufferWriter"/>.</exception>
    public RpcWriteStatus TryComplete(out bool hasBody)
    {
        hasBody = false;
        if (_output is null || _closed)
        {
            _closed = true;
            return RpcWriteStatus.InvalidState;
        }

        _closed = true;
        if (_isBatch && _count != 0)
        {
            RpcWriteStatus status = RpcJsonOutput.TryWriteByte(_output, (byte)']');
            if (status != RpcWriteStatus.Success)
            {
                return status;
            }
        }

        hasBody = _count != 0;
        return RpcWriteStatus.Success;
    }
}
