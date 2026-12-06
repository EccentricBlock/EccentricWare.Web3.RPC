using System.Buffers;

namespace EccentricWare.Web3.RPC.Writing;

/// <summary>
/// Writes one JSON-RPC error response object, such as the single error for <c>InvalidJson</c> or an empty batch (§6.7):
/// <c>{"jsonrpc":"2.0","id":…,"error":{"code":…,"message":"…"}}</c>, with no whitespace. The static
/// <see cref="TryWriteRejection"/> writes the whole response for a rejected parse straight from its envelope.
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

    /// <summary>
    /// Writes the whole client response for a request parse that rejected everything it read (§6.7, §7.4, §20 DR2), and
    /// suggests the HTTP status. Pass what the parser returned: its status and its envelope, <c>default</c> included.
    /// </summary>
    /// <param name="envelope">
    /// The request envelope the parser returned. A <c>default</c> envelope (ingest failed, §7.1) is accepted with a failing
    /// <paramref name="status"/>. The method neither disposes nor changes it.
    /// </param>
    /// <param name="status">The status the parser returned, which equals <c>envelope.Status</c> for a valid envelope.</param>
    /// <param name="mapping">The codes and messages, usually <see cref="RpcErrorMapping.Default"/>.</param>
    /// <param name="output">The destination for the response body.</param>
    /// <param name="rejected">
    /// Whether to forward nothing. It fails closed: it is <see langword="false"/> only on
    /// <see cref="RpcWriteStatus.Success"/> with nothing to reject.
    /// <list type="bullet">
    /// <item><see langword="true"/> with <see cref="RpcWriteStatus.Success"/>: the parse rejected everything, and
    /// <paramref name="output"/> holds the complete response body (never empty). Send it, and forward nothing.</item>
    /// <item><see langword="true"/> with any other result: do not forward. Nothing usable was written, so discard
    /// <paramref name="output"/> and send a generic error (for example HTTP 500 or 503) or close the connection.</item>
    /// <item><see langword="false"/> (only with <see cref="RpcWriteStatus.Success"/>): nothing was written because at
    /// least one valid message (a request or a notification) survives. That covers a fully successful envelope, and a
    /// batch whose profile isolates failing items (<see cref="Parsing.RpcProfile.IsolateFailingBatchItems"/>,
    /// <see cref="Parsing.RpcProfile.IsolateNonObjectBatchItems"/>) and keeps failed items beside its valid ones. It
    /// does <b>not</b> mean the payload is safe to forward as it is; see the remarks.</item>
    /// </list>
    /// </param>
    /// <param name="httpStatus">
    /// The suggested HTTP status (§7.4) on <see cref="RpcWriteStatus.Success"/> with <paramref name="rejected"/>
    /// <see langword="true"/>: the payload status's row for a single error object (400, 408, 413 or 503, else 200), and
    /// 200 for an array or a message-level error. 0 otherwise, including every failure.
    /// </param>
    /// <returns>
    /// <see cref="RpcWriteStatus.Success"/>, with <paramref name="rejected"/> saying whether a response was written;
    /// <see cref="RpcWriteStatus.InvalidArgument"/> when <paramref name="status"/> does not match the envelope (a valid
    /// envelope with another status, or a <c>default</c> envelope with <c>Success</c> or an undefined status), the
    /// envelope is not a request, or the envelope cannot be framed (a <c>Success</c> envelope with no messages, an exposed
    /// id that fails the writers' id check, or a non-batch envelope with more than one message); <see cref="RpcWriteStatus.ResourceExhausted"/> when the output
    /// refuses the space. After a failure the output may hold part of a batch: discard it (§11.1). Every failure sets
    /// <paramref name="rejected"/> to <see langword="true"/>, so a caller that branches on it alone never forwards.
    /// </returns>
    /// <remarks>
    /// <para>
    /// <b>Forwarding after <paramref name="rejected"/> is <see langword="false"/>.</b> Forward the payload's bytes as
    /// they are (raw) only when <see cref="RpcParseResult.AllMessagesSucceeded"/> is <see langword="true"/> (the
    /// payload status and every message status are <c>Success</c>) and no message carries a flag in
    /// <see cref="RpcFlagSets.RawForwardingUnsafe"/> for the node's dialect. A payload that holds a failed message must
    /// never be forwarded raw: the node would run the failed message too, possibly as something other than what the
    /// library inspected (a duplicate <c>method</c> member, for example). Reject every message that carries a
    /// <see cref="RpcFlagSets.RawForwardingUnsafe"/> flag: only canonical forwarding makes it safe, and 0.1.0 has no
    /// canonicaliser, forward builder or batch merger (§11.4 to §11.6); they arrive in a later version. To drop failed
    /// items, build a new body from the <see cref="RpcMessage.Range"/> slices of the remaining
    /// <see cref="RpcMessageStatus.Success"/> messages and answer the others yourself, or reject the payload (§20 DR27).
    /// </para>
    /// <para>What gets written:</para>
    /// <list type="bullet">
    /// <item>A payload-level failure with no messages (syntax errors, <c>TrailingContent</c>, <c>EmptyBatch</c>,
    /// <c>BatchTooLarge</c>, ingest failures and the rest): one error object with <c>id: null</c>, since no id is exposed
    /// (§7.1).</item>
    /// <item><c>InvalidItem</c>, <c>MixedBatch</c> and <c>DuplicateId</c>: an array with one entry per item, in request
    /// order. A failing item gets its own error, with its id as exposed or <c>null</c>. Under <c>DuplicateId</c>, a valid
    /// item marked <see cref="RpcMessageFlags.DuplicateIdInBatch"/> gets the <c>DuplicateId</c> error with its id. Every
    /// other valid request gets -32600 <see cref="RpcErrorMapping.BatchRejectedMessageUtf8"/> with its id, and a valid
    /// notification gets nothing. The envelope reports the lowest applicable status (§6.8), so when <c>InvalidItem</c> or
    /// <c>MixedBatch</c> outranks <c>DuplicateId</c>, valid items with duplicate ids get <c>Batch rejected</c>.</item>
    /// <item>A <c>Success</c> envelope whose messages all failed: each message's own error, as one object for a single
    /// message or an array for a batch.</item>
    /// </list>
    /// <para>
    /// A <c>Success</c> envelope with at least one valid message writes nothing, even when other items failed: their
    /// errors are the caller's to write until the batch merger arrives.
    /// </para>
    /// <para>
    /// A message is a notification only when it is a valid request with no id; a failing id-less item gets an error with
    /// <c>id: null</c> (§6.7, §11.5). An <see cref="RpcMessageStatus.InvalidEscape"/> maps to -32600 when the parser found
    /// it in a member name and to -32602 in a value (§7.4). The <c>Undecided</c> path and consumer dispositions (§11.3)
    /// belong to the batch merger. Allocates nothing.
    /// </para>
    /// <para>
    /// An output other than <see cref="Buffers.PooledBufferWriter"/> is used through
    /// <see cref="IBufferWriter{T}.GetSpan"/>, and its exceptions propagate.
    /// </para>
    /// </remarks>
    /// <exception cref="ArgumentNullException"><paramref name="mapping"/> or <paramref name="output"/> is <see langword="null"/>.</exception>
    /// <exception cref="ObjectDisposedException">
    /// The envelope was disposed, or the output is a disposed <see cref="Buffers.PooledBufferWriter"/>.
    /// </exception>
    public static RpcWriteStatus TryWriteRejection(
        RpcEnvelope envelope,
        RpcParseStatus status,
        RpcErrorMapping mapping,
        IBufferWriter<byte> output,
        out bool rejected,
        out int httpStatus)
    {
        ArgumentNullException.ThrowIfNull(mapping);
        ArgumentNullException.ThrowIfNull(output);
        RpcWriteStatus result = TryWriteRejectionCore(envelope, status, mapping, output, out rejected, out httpStatus);
        if (result != RpcWriteStatus.Success)
        {
            // Fail closed: whatever went wrong, the answer is "do not forward" (an InvalidJson payload whose error
            // the output refused must not read as "nothing to reject").
            rejected = true;
            httpStatus = 0;
        }

        return result;
    }

    private static RpcWriteStatus TryWriteRejectionCore(
        RpcEnvelope envelope,
        RpcParseStatus status,
        RpcErrorMapping mapping,
        IBufferWriter<byte> output,
        out bool rejected,
        out int httpStatus)
    {
        rejected = false;
        httpStatus = 0;
        if (envelope.IsDefault)
        {
            // §7.1: ingest failed, so there is no envelope and no id to echo.
            return RpcErrorMapping.TryGetCode(status, out _)
                ? TryWritePayloadError(status, mapping, output, out rejected, out httpStatus)
                : RpcWriteStatus.InvalidArgument;
        }

        if (envelope.Status != status || envelope.Direction != RpcDirection.ClientToServer)
        {
            return RpcWriteStatus.InvalidArgument;
        }

        int count = envelope.Count;
        if (status != RpcParseStatus.Success)
        {
            // Only the batch statuses keep messages (§6.7, §20 DR2). Any other status exposes no id (§7.1), even if a
            // message were present.
            bool perItem = status is RpcParseStatus.InvalidItem or RpcParseStatus.MixedBatch or RpcParseStatus.DuplicateId
                && envelope.IsBatch
                && count != 0;
            return perItem
                ? TryWriteMessages(envelope, status, mapping, output, count, RpcErrorMapping.GetHttpStatus(status), out rejected, out httpStatus)
                : TryWritePayloadError(status, mapping, output, out rejected, out httpStatus);
        }

        // A Success envelope is a whole rejection only when every message failed: a valid message may still go upstream
        // (re-framed when any item failed), and a valid notification runs there even though it gets no reply (§6.7).
        if (count == 0)
        {
            // No parse produces a Success envelope without messages; refuse it rather than answer "forward".
            return RpcWriteStatus.InvalidArgument;
        }

        for (int i = 0; i < count; i++)
        {
            if (envelope.GetRef(i).Status == RpcMessageStatus.Success)
            {
                return RpcWriteStatus.Success;
            }
        }

        return TryWriteMessages(envelope, status, mapping, output, count, 200, out rejected, out httpStatus);
    }

    private static RpcWriteStatus TryWritePayloadError(
        RpcParseStatus status,
        RpcErrorMapping mapping,
        IBufferWriter<byte> output,
        out bool rejected,
        out int httpStatus)
    {
        rejected = false;
        httpStatus = 0;
        RpcWriteStatus written = RpcJsonOutput.TryWriteError(output, prefix: 0, reserve: 0, idToken: default, RpcErrorMapping.GetCode(status), mapping.GetMessageUtf8(status));
        if (written == RpcWriteStatus.Success)
        {
            rejected = true;
            httpStatus = RpcErrorMapping.GetHttpStatus(status);
        }

        return written;
    }

    // One entry per message in request order, framed as the request was (§6.7, §11.5).
    private static RpcWriteStatus TryWriteMessages(
        RpcEnvelope envelope,
        RpcParseStatus status,
        RpcErrorMapping mapping,
        IBufferWriter<byte> output,
        int count,
        int suggestedHttpStatus,
        out bool rejected,
        out int httpStatus)
    {
        httpStatus = 0;
        RpcBatchWriter writer = new(output, envelope.IsBatch);
        for (int i = 0; i < count; i++)
        {
            RpcMessage message = envelope[i];
            int code;
            ReadOnlySpan<byte> text;
            if (message.Status != RpcMessageStatus.Success)
            {
                bool inMemberName = message.Status == RpcMessageStatus.InvalidEscape && envelope.IsMessageErrorInMemberName(i);
                code = RpcErrorMapping.GetCode(message.Status, inMemberName);
                text = mapping.GetMessageUtf8(message.Status, inMemberName);
            }
            else if (message.Kind == RpcMessageKind.Notification)
            {
                // JSON-RPC 2.0 forbids a reply to a notification, whatever happens to the batch (§6.7).
                continue;
            }
            else if (status == RpcParseStatus.DuplicateId && (message.Flags & RpcMessageFlags.DuplicateIdInBatch) != 0)
            {
                code = RpcErrorMapping.GetCode(status);
                text = mapping.GetMessageUtf8(status);
            }
            else
            {
                code = (int)RpcErrorCode.InvalidRequest;
                text = RpcErrorMapping.BatchRejectedMessageUtf8;
            }

            RpcWriteStatus written = writer.TryWriteError(envelope.Slice(message.IdRange), code, text);
            if (written != RpcWriteStatus.Success)
            {
                rejected = false;
                return Framing(written);
            }
        }

        RpcWriteStatus completed = writer.TryComplete(out bool hasBody);
        if (completed != RpcWriteStatus.Success)
        {
            rejected = false;
            return Framing(completed);
        }

        // A rejection always answers at least one item; no entry means an envelope no parse produces. Refuse it rather
        // than report "not rejected", which would tell the caller to forward.
        rejected = hasBody;
        httpStatus = hasBody ? suggestedHttpStatus : 0;
        return hasBody ? RpcWriteStatus.Success : RpcWriteStatus.InvalidArgument;
    }

    // The batch writer's InvalidState means this envelope cannot be framed (for example two messages in a non-batch
    // envelope). It is the envelope's fault, not a faulted writer the caller holds (§11.1).
    private static RpcWriteStatus Framing(RpcWriteStatus status) =>
        status == RpcWriteStatus.InvalidState ? RpcWriteStatus.InvalidArgument : status;
}
