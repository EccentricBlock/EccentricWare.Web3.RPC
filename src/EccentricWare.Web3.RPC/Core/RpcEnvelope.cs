using System.Buffers;
using System.Buffers.Text;
using System.Diagnostics.CodeAnalysis;
using System.Runtime.CompilerServices;
using EccentricWare.Web3.RPC.Buffers;
using EccentricWare.Web3.RPC.Fields;
// Core depends on Writing by design: CopyTo returns RpcWriteStatus (Appendix F), which §4.2 places in Writing.
using EccentricWare.Web3.RPC.Writing;

namespace EccentricWare.Web3.RPC;

/// <summary>
/// A handle to one parsed payload and everything derived from it (§5.3, §7.2). The handle is 16 bytes: a reference to
/// pooled state and the generation it was issued for. Dispose it once you are done; the state then returns to the pool.
/// </summary>
/// <remarks>
/// <para>
/// <b>After disposal.</b> Copies of a handle share its state, so disposing any copy invalidates all of them. Every member
/// except <see cref="IsValid"/>, <see cref="Dispose"/> and the equality members then throws
/// <see cref="ObjectDisposedException"/>, in Release builds too. A <c>default</c> handle behaves like a disposed one.
/// </para>
/// <para>
/// <b>By-value members</b> (the indexer, <see cref="TryGetField"/>, <see cref="TryGetParam"/>,
/// <see cref="GetMessageError"/>, <see cref="TryGetIdInt64"/>, <see cref="CopyTo"/> and the envelope-level properties) check the generation before
/// and after copying. A stale handle therefore never returns data from a recycled state, even when another thread
/// disposes and reuses the state during the call: the call throws instead.
/// </para>
/// <para>
/// <b>Spans and references</b> (<see cref="GetPayload"/>, <see cref="Slice"/>, <see cref="GetFields"/>,
/// <see cref="GetMethodName"/>, <see cref="GetIdToken"/>, <see cref="GetRef"/>) are checked when you take them.
/// Anything you take before <see cref="Dispose"/> points into returned buffers afterwards (R6), so copy what you need
/// first.
/// </para>
/// <para>
/// <b>Threading.</b> An envelope is not thread-safe (§4.5). One logical request path uses it, and it may cross
/// <c>await</c> boundaries; spans taken from it may not. <see cref="Dispose"/> is safe to call from several threads at
/// once, and only one call releases the state.
/// </para>
/// </remarks>
public readonly struct RpcEnvelope : IDisposable, IEquatable<RpcEnvelope>
{
    private readonly EnvelopeState? _state;
    private readonly long _generation;

    internal RpcEnvelope(EnvelopeState state, long generation)
    {
        _state = state;
        _generation = generation;
    }

    /// <summary>
    /// Whether the handle still refers to live state: <see langword="false"/> for <c>default</c> and after any copy is
    /// disposed. Under concurrent disposal the answer can be out of date by the time you act on it.
    /// </summary>
    public bool IsValid
    {
        get
        {
            EnvelopeState? state = _state;
            return state is not null && Volatile.Read(ref state.Generation) == _generation;
        }
    }

    /// <summary>The payload-level status. Check each message's <see cref="RpcMessage.Status"/> too (§6.8).</summary>
    /// <exception cref="ObjectDisposedException">The envelope is disposed or <c>default</c>.</exception>
    public RpcParseStatus Status
    {
        get
        {
            EnvelopeState state = Enter();
            RpcParseStatus value = state.Status;
            Exit(state);
            return value;
        }
    }

    /// <summary>Notable facts about the whole payload.</summary>
    /// <exception cref="ObjectDisposedException">The envelope is disposed or <c>default</c>.</exception>
    public RpcEnvelopeFlags Flags
    {
        get
        {
            EnvelopeState state = Enter();
            RpcEnvelopeFlags value = state.Flags;
            Exit(state);
            return value;
        }
    }

    /// <summary>The payload's protocol, from the parse context.</summary>
    /// <exception cref="ObjectDisposedException">The envelope is disposed or <c>default</c>.</exception>
    public RpcProtocol Protocol
    {
        get
        {
            EnvelopeState state = Enter();
            RpcProtocol value = state.Protocol;
            Exit(state);
            return value;
        }
    }

    /// <summary>Whether the payload is a request or a response.</summary>
    /// <exception cref="ObjectDisposedException">The envelope is disposed or <c>default</c>.</exception>
    public RpcDirection Direction
    {
        get
        {
            EnvelopeState state = Enter();
            RpcDirection value = state.Direction;
            Exit(state);
            return value;
        }
    }

    /// <summary>The transport the payload arrived on, from the parse context.</summary>
    /// <exception cref="ObjectDisposedException">The envelope is disposed or <c>default</c>.</exception>
    public RpcTransportKind Transport
    {
        get
        {
            EnvelopeState state = Enter();
            RpcTransportKind value = state.Transport;
            Exit(state);
            return value;
        }
    }

    /// <summary>The exchange id that ties this payload's events together.</summary>
    /// <exception cref="ObjectDisposedException">The envelope is disposed or <c>default</c>.</exception>
    public long ExchangeId
    {
        get
        {
            EnvelopeState state = Enter();
            long value = state.ExchangeId;
            Exit(state);
            return value;
        }
    }

    /// <summary>Whether the payload's root is an array.</summary>
    /// <exception cref="ObjectDisposedException">The envelope is disposed or <c>default</c>.</exception>
    public bool IsBatch
    {
        get
        {
            EnvelopeState state = Enter();
            bool value = state.IsBatch;
            Exit(state);
            return value;
        }
    }

    /// <summary>The number of messages. Valid indexes run from 0 to <c>Count - 1</c>.</summary>
    /// <exception cref="ObjectDisposedException">The envelope is disposed or <c>default</c>.</exception>
    public int Count
    {
        get
        {
            EnvelopeState state = Enter();
            int value = state.MessageCount;
            Exit(state);
            return value;
        }
    }

    /// <summary>
    /// The payload's length in bytes. Ranges below it point into the payload; ranges at or above it point into the
    /// arena (§5.2).
    /// </summary>
    /// <exception cref="ObjectDisposedException">The envelope is disposed or <c>default</c>.</exception>
    public int PayloadLength
    {
        get
        {
            EnvelopeState state = Enter();
            int value = state.PayloadLength;
            Exit(state);
            return value;
        }
    }

    /// <summary>Copies message <paramref name="index"/>. The copy stays readable after <see cref="Dispose"/>.</summary>
    /// <param name="index">From 0 to <see cref="Count"/> - 1.</param>
    /// <returns>The message.</returns>
    /// <exception cref="ObjectDisposedException">The envelope is disposed or <c>default</c>, or was disposed during the call.</exception>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="index"/> is outside the envelope.</exception>
    public RpcMessage this[int index]
    {
        get
        {
            EnvelopeState state = Enter();
            bool found = state.TryReadMessage(index, out RpcMessage message);
            Exit(state);
            if (!found)
            {
                ThrowIndexOutOfRange(index);
            }

            return message;
        }
    }

    /// <summary>Tests two handles for the same state and generation.</summary>
    /// <param name="left">The first handle.</param>
    /// <param name="right">The second handle.</param>
    /// <returns><see langword="true"/> when both refer to the same parse.</returns>
    public static bool operator ==(RpcEnvelope left, RpcEnvelope right) => left.Equals(right);

    /// <summary>Tests two handles for different states or generations.</summary>
    /// <param name="left">The first handle.</param>
    /// <param name="right">The second handle.</param>
    /// <returns><see langword="true"/> when they refer to different parses.</returns>
    public static bool operator !=(RpcEnvelope left, RpcEnvelope right) => !left.Equals(right);

    /// <summary>
    /// Returns a reference to message <paramref name="index"/> without copying it. The reference is invalid after
    /// <see cref="Dispose"/>; use the indexer when you need the message afterwards.
    /// </summary>
    /// <param name="index">From 0 to <see cref="Count"/> - 1.</param>
    /// <returns>A read-only reference into the message table.</returns>
    /// <exception cref="ObjectDisposedException">The envelope is disposed or <c>default</c>.</exception>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="index"/> is outside the envelope.</exception>
    public ref readonly RpcMessage GetRef(int index)
    {
        EnvelopeState state = Enter();
        ref readonly RpcMessage message = ref state.FindMessage(index);
        if (Unsafe.IsNullRef(in message))
        {
            // Stale (recycled under this call) throws ObjectDisposedException; otherwise the caller's index is wrong.
            Exit(state);
            ThrowIndexOutOfRange(index);
        }

        return ref message;
    }

    /// <summary>Gets message <paramref name="index"/>'s status and the absolute payload offset of its fault.</summary>
    /// <param name="index">From 0 to <see cref="Count"/> - 1.</param>
    /// <returns>The status, and the absolute offset the parser recorded for this message, or -1 when it recorded none.</returns>
    /// <exception cref="ObjectDisposedException">The envelope is disposed or <c>default</c>, or was disposed during the call.</exception>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="index"/> is outside the envelope.</exception>
    public (RpcMessageStatus Status, int Offset) GetMessageError(int index)
    {
        EnvelopeState state = Enter();
        bool found = state.TryReadMessage(index, out RpcMessage message);
        int offset = state.ReadErrorOffset(index);
        Exit(state);
        if (!found)
        {
            ThrowIndexOutOfRange(index);
        }

        return (message.Status, offset);
    }

    /// <summary>
    /// Returns the payload exactly as it was received: all <see cref="PayloadLength"/> bytes the parser read, a
    /// byte-order mark included, and nothing from the arena. The span is invalid after <see cref="Dispose"/>.
    /// </summary>
    /// <returns>The payload bytes.</returns>
    /// <exception cref="ObjectDisposedException">The envelope is disposed or <c>default</c>, or was disposed during the call.</exception>
    /// <exception cref="InvalidOperationException">
    /// A borrowed payload is no longer readable: its <see cref="MemoryManager{T}"/> threw, for example because it was
    /// disposed before the envelope.
    /// </exception>
    /// <remarks>
    /// <para>
    /// <b>Forwarding raw.</b> Send these bytes upstream only when <see cref="RpcParseResult.AllMessagesSucceeded"/> is
    /// <see langword="true"/> (for the synchronous overloads: the payload status and every message status are
    /// <c>Success</c>) and, for every message, rules 3, 6 and 7 of the package README's consumer contract hold: no
    /// flag in <see cref="RpcFlagSets.RawForwardingUnsafe(Parsing.RpcDialect)"/> for the dialect you parsed with, a
    /// method you allow explicitly (every 0.1.0 method is <c>Unlisted</c>), and no
    /// <see cref="RpcFlagSets.InspectionIncomplete"/> flag you have not decided to accept (§15.3, §20 DR27). A payload with a failed message must never go upstream
    /// raw: the node would run the failed message too, perhaps as a method other than the one inspected (§20 DR17).
    /// Otherwise re-frame from the <see cref="RpcMessage.Range"/> slices of the remaining <c>Success</c> messages, or
    /// reject the payload.
    /// </para>
    /// <para>
    /// <b>Byte-order mark.</b> The bytes include any byte-order mark. <c>Strict</c> rejects one
    /// (<see cref="RpcParseStatus.BomNotAllowed"/>); <c>Compatible</c> and <c>Permissive</c> skip it while parsing, but
    /// it stays in these bytes, so a body forwarded raw still starts with it. A node that refuses a byte-order mark
    /// rejects that body, which fails closed. Re-framing drops it.
    /// </para>
    /// <para>
    /// <b>Source.</b> Every entry point leaves the payload contiguous, so this is always one span. For
    /// <see cref="Parsing.RpcParser.TryParseRequestBorrowed"/> it is the caller's memory (its array, or its memory
    /// manager's span), which must stay unmodified until disposal. For the span, sequence and stream entry points it is
    /// the envelope's pooled copy, so it never includes bytes read past the payload.
    /// </para>
    /// <para>
    /// <b>After disposal.</b> The span is checked only when you take it (R6). Used after <see cref="Dispose"/>, including
    /// a concurrent one on another thread, it points into buffers the pool may already have handed to another payload,
    /// so it can show another client's request bytes, not just stale or cleared ones. Never keep it past disposal or
    /// across an <c>await</c>.
    /// </para>
    /// <para>
    /// To keep the bytes past <see cref="Dispose"/>, copy them, for example with <see cref="CopyTo"/> and
    /// <c>new JsonRange(0, PayloadLength)</c>; there is no <see cref="Memory{T}"/> accessor (§5.3).
    /// </para>
    /// </remarks>
    public ReadOnlySpan<byte> GetPayload()
    {
        EnvelopeState state = Enter();
        bool resolved = state.TryResolve(new JsonRange(0, state.PayloadLength), out ReadOnlySpan<byte> payload);

        // The length comes from the state, not the caller, so check the generation again (seqlock, §5.3): a recycle
        // during the call could otherwise return another payload's bytes, or an empty span read as an empty body. A
        // memory manager's GetSpan is caller code and may even dispose this envelope.
        Exit(state);
        if (!resolved)
        {
            ThrowPayloadUnreadable();
        }

        return payload;
    }

    /// <summary>
    /// Returns the bytes of <paramref name="range"/>, from the payload or the arena. The span is invalid after
    /// <see cref="Dispose"/>.
    /// </summary>
    /// <param name="range">A range this envelope produced. Empty ranges give an empty span.</param>
    /// <returns>The bytes.</returns>
    /// <exception cref="ObjectDisposedException">The envelope is disposed or <c>default</c>.</exception>
    /// <exception cref="ArgumentOutOfRangeException">
    /// <paramref name="range"/> is not inside the payload or inside one arena chunk's committed bytes.
    /// </exception>
    /// <remarks>
    /// A range carries no owner. A range from another envelope that happens to fall inside this one's address space
    /// resolves silently to this envelope's bytes, so pass only ranges this envelope produced.
    /// </remarks>
    public ReadOnlySpan<byte> Slice(JsonRange range)
    {
        EnvelopeState state = Enter();
        if (!state.TryResolve(range, out ReadOnlySpan<byte> bytes))
        {
            Exit(state);
            ThrowRangeOutOfBounds(range);
        }

        return bytes;
    }

    /// <summary>
    /// Copies the bytes of <paramref name="range"/> to <paramref name="destination"/>. Use it to keep bytes past
    /// <see cref="Dispose"/>; the envelope offers no <see cref="Memory{T}"/> accessor (§5.3).
    /// </summary>
    /// <param name="range">A range this envelope produced.</param>
    /// <param name="destination">The writer to append to. Advanced only after the copy is confirmed current.</param>
    /// <returns>
    /// <see cref="RpcWriteStatus.Success"/>; <see cref="RpcWriteStatus.InvalidArgument"/> when the range does not
    /// resolve or the writer returns a span shorter than asked; <see cref="RpcWriteStatus.ResourceExhausted"/> when a
    /// <see cref="PooledBufferWriter"/>'s budget refuses the growth.
    /// </returns>
    /// <exception cref="ObjectDisposedException">The envelope is disposed or <c>default</c>, or was disposed during the call.</exception>
    /// <exception cref="ArgumentNullException"><paramref name="destination"/> is <see langword="null"/>.</exception>
    public RpcWriteStatus CopyTo(JsonRange range, IBufferWriter<byte> destination)
    {
        EnvelopeState state = Enter();
        ArgumentNullException.ThrowIfNull(destination);

        // Validate against the current state before touching the caller's writer, so a stale handle neither grows the
        // writer nor charges its budget. The length comes from the caller's range, never from state data.
        bool resolves = state.TryResolve(range, out _);
        Exit(state);
        int length = range.Length;
        if (!resolves)
        {
            return RpcWriteStatus.InvalidArgument;
        }

        if (length == 0)
        {
            return RpcWriteStatus.Success;
        }

        // The writer is caller code: it may block, re-enter or dispose this envelope. Take the target before the
        // source, so the source is resolved after any such side effect.
        Span<byte> target;
        if (destination is PooledBufferWriter pooled)
        {
            if (!pooled.TryGetSpan(length, out target))
            {
                Exit(state);
                return RpcWriteStatus.ResourceExhausted;
            }
        }
        else
        {
            target = destination.GetSpan(length);
        }

        if (target.Length < length)
        {
            // A disposal during GetSpan is reported as such, not as the writer's fault.
            Exit(state);
            return RpcWriteStatus.InvalidArgument;
        }

        // No generation check here: the one after the copy covers a recycle by the writer or by another thread, and
        // wipes whatever was copied.
        bool copied = state.TryResolve(range, out ReadOnlySpan<byte> source) && source.Length == length;
        if (copied)
        {
            source.CopyTo(target);
        }

        // Seqlock: if the state was recycled while copying, the bytes belong to another payload. Wipe them before
        // throwing, because writers such as PooledBufferWriter neither clear nor expose bytes past their written count.
        // If the caller misuses a span after dispose (R6) and the writer's span aliases it, the wipe zeroes that memory
        // too; that is the accepted R6 hazard.
        if (!IsCurrent(state))
        {
            target[..length].Clear();
            ThrowDisposed();
        }

        if (!copied)
        {
            return RpcWriteStatus.InvalidArgument;
        }

        destination.Advance(length);
        return RpcWriteStatus.Success;
    }

    /// <summary>Returns message <paramref name="index"/>'s fields. The span is invalid after <see cref="Dispose"/>.</summary>
    /// <param name="index">From 0 to <see cref="Count"/> - 1.</param>
    /// <returns>The fields, in extraction order.</returns>
    /// <exception cref="ObjectDisposedException">The envelope is disposed or <c>default</c>.</exception>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="index"/> is outside the envelope.</exception>
    public ReadOnlySpan<RpcField> GetFields(int index)
    {
        EnvelopeState state = Enter();
        if (!state.TryReadMessage(index, out RpcMessage message))
        {
            Exit(state);
            ThrowIndexOutOfRange(index);
        }

        if (!state.TryGetFieldSlice(message.FieldStart, message.FieldCount, out ReadOnlySpan<RpcField> fields))
        {
            Exit(state);
            ThrowInconsistent();
        }

        return fields;
    }

    /// <summary>Finds the first field of message <paramref name="index"/> with id <paramref name="id"/>.</summary>
    /// <param name="index">From 0 to <see cref="Count"/> - 1.</param>
    /// <param name="id">The field id.</param>
    /// <param name="field">A copy of the field, or <c>default</c> when absent.</param>
    /// <returns><see langword="true"/> when the message has the field.</returns>
    /// <exception cref="ObjectDisposedException">The envelope is disposed or <c>default</c>, or was disposed during the call.</exception>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="index"/> is outside the envelope.</exception>
    public bool TryGetField(int index, RpcFieldId id, out RpcField field)
    {
        EnvelopeState state = Enter();
        bool found = state.TryReadMessage(index, out RpcMessage message);
        bool sliced = state.TryGetFieldSlice(message.FieldStart, message.FieldCount, out ReadOnlySpan<RpcField> fields);
        int hit = -1;
        RpcField value = default;
        for (int i = 0; i < fields.Length; i++)
        {
            if (fields[i].Id == id)
            {
                value = fields[i];
                hit = i;
                break;
            }
        }

        Exit(state);
        ThrowIfNotReadable(found, sliced, index);
        field = value;
        return hit >= 0;
    }

    /// <summary>Finds the field of message <paramref name="index"/> that holds positional parameter <paramref name="paramIndex"/>.</summary>
    /// <param name="index">From 0 to <see cref="Count"/> - 1.</param>
    /// <param name="paramIndex">The position in <c>params</c>, zero or more. Positions from 255 up never match.</param>
    /// <param name="field">A copy of the field, or <c>default</c> when absent.</param>
    /// <returns><see langword="true"/> when the message has a field for that position.</returns>
    /// <exception cref="ObjectDisposedException">The envelope is disposed or <c>default</c>, or was disposed during the call.</exception>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="index"/> is outside the envelope, or <paramref name="paramIndex"/> is negative.</exception>
    public bool TryGetParam(int index, int paramIndex, out RpcField field)
    {
        EnvelopeState state = Enter();
        ArgumentOutOfRangeException.ThrowIfNegative(paramIndex);
        bool found = state.TryReadMessage(index, out RpcMessage message);
        bool sliced = state.TryGetFieldSlice(message.FieldStart, message.FieldCount, out ReadOnlySpan<RpcField> fields);
        int hit = -1;
        RpcField value = default;
        if (paramIndex < RpcField.NotPositional)
        {
            for (int i = 0; i < fields.Length; i++)
            {
                if (fields[i].ParamIndex == paramIndex)
                {
                    value = fields[i];
                    hit = i;
                    break;
                }
            }
        }

        Exit(state);
        ThrowIfNotReadable(found, sliced, index);
        field = value;
        return hit >= 0;
    }

    /// <summary>
    /// Returns message <paramref name="index"/>'s method name, unescaped. Empty when the message has no method, and for
    /// every failed message: its params range is empty too, and only its raw <see cref="RpcMessage.Range"/>, which may
    /// hold a decoy, and a valid id remain (§20 DR17). The span is invalid after <see cref="Dispose"/>.
    /// </summary>
    /// <param name="index">From 0 to <see cref="Count"/> - 1.</param>
    /// <returns>The method name bytes.</returns>
    /// <exception cref="ObjectDisposedException">The envelope is disposed or <c>default</c>.</exception>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="index"/> is outside the envelope.</exception>
    public ReadOnlySpan<byte> GetMethodName(int index) => Slice(this[index].MethodRange);

    /// <summary>
    /// Returns message <paramref name="index"/>'s raw id token. Empty when the message has no id or the parser did not
    /// expose it (§7.1). The span is invalid after <see cref="Dispose"/>.
    /// </summary>
    /// <param name="index">From 0 to <see cref="Count"/> - 1.</param>
    /// <returns>The id token bytes, exactly as received.</returns>
    /// <exception cref="ObjectDisposedException">The envelope is disposed or <c>default</c>.</exception>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="index"/> is outside the envelope.</exception>
    public ReadOnlySpan<byte> GetIdToken(int index) => Slice(this[index].IdRange);

    /// <summary>Decodes message <paramref name="index"/>'s id when it is a JSON integer that fits in <see cref="long"/> (§7.3).</summary>
    /// <param name="index">From 0 to <see cref="Count"/> - 1.</param>
    /// <param name="id">The id, or 0 when it is not such an integer.</param>
    /// <returns><see langword="true"/> when <see cref="RpcMessage.IdKind"/> is <see cref="RpcIdKind.Integer"/> and the token decodes.</returns>
    /// <exception cref="ObjectDisposedException">The envelope is disposed or <c>default</c>, or was disposed during the call.</exception>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="index"/> is outside the envelope.</exception>
    public bool TryGetIdInt64(int index, out long id)
    {
        EnvelopeState state = Enter();
        bool found = state.TryReadMessage(index, out RpcMessage message);
        long value = 0;
        bool decoded = found
            && message.IdKind == RpcIdKind.Integer
            && state.TryResolve(message.IdRange, out ReadOnlySpan<byte> token)
            && !token.IsEmpty
            && Utf8Parser.TryParse(token, out value, out int consumed)
            && consumed == token.Length;
        Exit(state);
        if (!found)
        {
            ThrowIndexOutOfRange(index);
        }

        id = decoded ? value : 0;
        return decoded;
    }

    /// <summary>
    /// Releases the state and its buffers to the pool. Later calls, on this handle or any copy, do nothing.
    /// Safe to call concurrently: one compare-and-swap on the generation picks the single caller that releases.
    /// Does nothing on a <c>default</c> handle.
    /// </summary>
    public void Dispose()
    {
        EnvelopeState? state = _state;

        // The CAS is a full fence: it moves the generation on before any buffer is cleared or reused, so a reader's
        // second generation check sees the change whenever its copy could have seen reused data. Only the thread that
        // swaps the expected value releases; the generation is 64-bit and never wraps in practice.
        if (state is not null
            && Interlocked.CompareExchange(ref state.Generation, _generation + 1, _generation) == _generation)
        {
            state.ReleaseAndReturn();
        }
    }

    /// <inheritdoc/>
    public bool Equals(RpcEnvelope other) => ReferenceEquals(_state, other._state) && _generation == other._generation;

    /// <summary>Whether this is the <c>default</c> handle, which the parser returns after an ingest failure (§7.1).</summary>
    internal bool IsDefault => _state is null;

    /// <summary>
    /// The registry that parsed this payload (§4.6), for the <c>RegistryMismatch</c> checks of the correlator and the
    /// merger (§10.3, §11.5).
    /// </summary>
    /// <exception cref="ObjectDisposedException">The envelope is disposed or <c>default</c>, or was disposed during the call.</exception>
    internal Methods.RpcMethodRegistry? Registry
    {
        get
        {
            EnvelopeState state = Enter();
            Methods.RpcMethodRegistry? value = state.Registry;
            Exit(state);
            return value;
        }
    }

    /// <summary>
    /// Whether message <paramref name="index"/>'s <see cref="RpcMessageStatus.InvalidEscape"/> came from a member name
    /// (-32600) rather than a value (-32602) (§7.4).
    /// </summary>
    /// <exception cref="ObjectDisposedException">The envelope is disposed or <c>default</c>, or was disposed during the call.</exception>
    internal bool IsMessageErrorInMemberName(int index)
    {
        EnvelopeState state = Enter();
        bool value = state.IsMessageErrorInMemberName(index);
        Exit(state);
        return value;
    }

    /// <inheritdoc/>
    public override bool Equals([NotNullWhen(true)] object? obj) => obj is RpcEnvelope other && Equals(other);

    /// <inheritdoc/>
    public override int GetHashCode() =>
        HashCode.Combine(_state is null ? 0 : RuntimeHelpers.GetHashCode(_state), _generation);

    /// <summary>First half of the seqlock (§5.3): rejects a default or stale handle before any read.</summary>
    private EnvelopeState Enter()
    {
        EnvelopeState? state = _state;

        // Acquire: no read of the state's data can move before this check.
        if (state is null || Volatile.Read(ref state.Generation) != _generation)
        {
            ThrowDisposed();
        }

        return state;
    }

    /// <summary>Second half of the seqlock: throws if the state was recycled while the caller copied from it.</summary>
    private void Exit(EnvelopeState state)
    {
        if (!IsCurrent(state))
        {
            ThrowDisposed();
        }
    }

    /// <summary>The seqlock's second generation check, without throwing.</summary>
    private bool IsCurrent(EnvelopeState state)
    {
        // Full fence: the copy's loads complete before the generation is read again. A volatile read alone is only an
        // acquire, which lets earlier loads drift past it on ARM64 (seqlock, §5.3).
        Interlocked.MemoryBarrier();
        return Volatile.Read(ref state.Generation) == _generation;
    }

    private static void ThrowIfNotReadable(bool found, bool sliced, int index)
    {
        if (!found)
        {
            ThrowIndexOutOfRange(index);
        }

        if (!sliced)
        {
            ThrowInconsistent();
        }
    }

    [DoesNotReturn]
    private static void ThrowDisposed() =>
        throw new ObjectDisposedException(nameof(RpcEnvelope), "The envelope is disposed or default.");

    [DoesNotReturn]
    private static void ThrowIndexOutOfRange(int index) =>
        throw new ArgumentOutOfRangeException(nameof(index), index, "The index must be from 0 to Count - 1.");

    [DoesNotReturn]
    private static void ThrowRangeOutOfBounds(JsonRange range) =>
        throw new ArgumentOutOfRangeException(nameof(range), $"The range ({range.Offset}, {range.Length}) does not lie inside the payload or one arena chunk.");

    [DoesNotReturn]
    private static void ThrowPayloadUnreadable() =>
        throw new InvalidOperationException(
            "The borrowed payload is no longer readable; keep it alive and unmodified until the envelope is disposed.");

    [DoesNotReturn]
    private static void ThrowInconsistent() =>
        throw new InvalidOperationException("The envelope's field table does not cover the message's fields.");
}
