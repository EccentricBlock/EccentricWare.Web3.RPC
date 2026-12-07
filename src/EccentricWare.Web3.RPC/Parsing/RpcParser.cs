using System.Buffers;
using EccentricWare.Web3.RPC.Buffers;
using EccentricWare.Web3.RPC.Diagnostics;
using EccentricWare.Web3.RPC.Ingest;
using EccentricWare.Web3.RPC.Methods;

namespace EccentricWare.Web3.RPC.Parsing;

/// <summary>
/// Parses JSON-RPC 2.0 request payloads into pooled <see cref="RpcEnvelope"/>s (§7.1). A parser is immutable and safe
/// to share across threads; create one per options and registry pair and reuse it.
/// </summary>
/// <remarks>
/// <para>
/// <b>Contract.</b> Every overload returns <c>error.Status</c>. When ingest succeeds, the envelope is valid even if the
/// status is not <see cref="RpcParseStatus.Success"/>, and you must dispose it. When ingest fails
/// (<see cref="RpcParseStatus.PayloadEmpty"/> to <see cref="RpcParseStatus.PayloadAborted"/>), the envelope is
/// <c>default</c>. <see cref="RpcParseStatus.PayloadEmpty"/> always comes with a <c>default</c> envelope, including a
/// whitespace-only or BOM-only body that only the walk detects. <see cref="RpcParseStatus.ResourceExhausted"/> always
/// comes with a <c>default</c> envelope too, including a refusal in the walk (the batch id check), which is treated like
/// a refusal during ingest; event 1006 still fires. Check the message statuses as well as the envelope status (§6.8,
/// §15.3).
/// </para>
/// <para>
/// <b>Error offsets.</b> <see cref="RpcParseStatus.PayloadTooLarge"/> points at the first byte past the limit,
/// <c>MaxPayloadBytes</c>, on every overload, including a body stream that turns out longer than the limit. The one
/// exception is <see cref="ParseRequestAsync"/> with a declared length above the limit: it is refused before any read,
/// so the offset is 0. Other ingest failures carry 0 on the in-memory overloads and the bytes read so far on
/// <see cref="ParseRequestAsync"/>.
/// </para>
/// <para>
/// <b>Exceptions.</b> No input throws (G5). Only caller errors do: a <see langword="null"/> stream, a negative declared
/// length, a context whose protocol is <see cref="RpcProtocol.Unknown"/> or undefined (§20 DR10), and cancellation of
/// your own token in <see cref="ParseRequestAsync"/>.
/// </para>
/// <para>
/// <b>Exchange ids and events.</b> A context with <see cref="RpcParseContext.ExchangeId"/> 0 gets an id from
/// <see cref="RpcEventHub.NextExchangeId"/>. Each parse emits its §13.4 events (1001 to 1006 and 2001) once, after the
/// walk, through <see cref="RpcOptions.Events"/>. A parse that ends in an exception before its outcome is known (your
/// cancellation, a stream that throws something other than an I/O, data or cancellation exception, a faulting clock or
/// pool) emits none: no status describes it, and you see the exception. Only a supplied pool that throws while a
/// state is returned after the events (an ingest failure, <see cref="RpcParseStatus.PayloadEmpty"/> or a walk's
/// <see cref="RpcParseStatus.ResourceExhausted"/>) throws after them.
/// </para>
/// <para>
/// <b>Stream faults.</b> <see cref="ParseRequestAsync"/> maps a body stream's <see cref="IOException"/>,
/// <see cref="InvalidDataException"/> (a corrupt compressed body), and a cancellation neither you nor the deadline
/// caused, alone or as the only parts of an <see cref="AggregateException"/>, to <see cref="RpcParseStatus.PayloadAborted"/>; the deadline
/// gives <see cref="RpcParseStatus.PayloadTimeout"/>. A stream that ignores cancellation still completes at the
/// deadline, with <see cref="RpcParseStatus.PayloadTimeout"/>; the library keeps that read's buffer out of the pool
/// until the stream lets go of it. The minimum data rate is checked over a sliding 2 s window as well as since the
/// start, so a body that sends a burst and then stalls times out soon after the grace period.
/// </para>
/// <para>
/// <b>Allocations.</b> None after warm-up, for single messages and batches within the limits, on every overload (§5.7).
/// </para>
/// <para>The response side (<c>TryParseResponse</c>, <c>ParseResponseAsync</c>) arrives in a later version.</para>
/// </remarks>
public sealed class RpcParser : IRpcPayloadParseStep
{
    private readonly RpcOptions _options;
    private readonly RpcMethodRegistry _registry;

    /// <summary>Creates a parser.</summary>
    /// <param name="options">The options: request limits, profile and dialect, ingest settings, pool, events and clock.</param>
    /// <param name="registry">The method registry used to classify each message.</param>
    /// <exception cref="ArgumentNullException"><paramref name="options"/> or <paramref name="registry"/> is <see langword="null"/>.</exception>
    public RpcParser(RpcOptions options, RpcMethodRegistry registry)
    {
        ArgumentNullException.ThrowIfNull(options);
        ArgumentNullException.ThrowIfNull(registry);
        _options = options;
        _registry = registry;
    }

    /// <summary>Parses a request payload, copying it once into a pooled buffer (§5.6).</summary>
    /// <param name="utf8">The UTF-8 payload.</param>
    /// <param name="context">The protocol, transport, exchange id and connection id.</param>
    /// <param name="envelope">The envelope: valid whenever ingest succeeded and the status is neither <see cref="RpcParseStatus.PayloadEmpty"/> nor <see cref="RpcParseStatus.ResourceExhausted"/>, otherwise <c>default</c>. Dispose a valid one.</param>
    /// <param name="error">The payload-level result: status, absolute offset and message index (-1 at payload level).</param>
    /// <returns><c>error.Status</c>.</returns>
    /// <exception cref="ArgumentOutOfRangeException"><c>context.Protocol</c> is <see cref="RpcProtocol.Unknown"/> or not a defined <see cref="RpcProtocol"/> value (§7.1, §20 DR10). Thrown before anything is rented or emitted.</exception>
    public RpcParseStatus TryParseRequest(ReadOnlySpan<byte> utf8, in RpcParseContext context, out RpcEnvelope envelope, out RpcParseError error)
    {
        ThrowIfNoProtocol(in context);
        RpcParseContext allocated = WithExchangeId(context);
        RpcParseStatus ingest = RpcPayloadReader.Read(utf8, _options, RpcDirection.ClientToServer, allocated, out EnvelopeState? state);
        return Complete(ingest, state, allocated, utf8.Length, out envelope, out error);
    }

    /// <summary>Parses a request payload held in one or more segments, copying it once into a pooled buffer (§5.6).</summary>
    /// <param name="utf8">The UTF-8 payload.</param>
    /// <param name="context">The protocol, transport, exchange id and connection id.</param>
    /// <param name="envelope">The envelope: valid whenever ingest succeeded and the status is neither <see cref="RpcParseStatus.PayloadEmpty"/> nor <see cref="RpcParseStatus.ResourceExhausted"/>, otherwise <c>default</c>. Dispose a valid one.</param>
    /// <param name="error">The payload-level result: status, absolute offset and message index (-1 at payload level).</param>
    /// <returns><c>error.Status</c>.</returns>
    /// <exception cref="ArgumentOutOfRangeException"><c>context.Protocol</c> is <see cref="RpcProtocol.Unknown"/> or not a defined <see cref="RpcProtocol"/> value (§7.1, §20 DR10). Thrown before anything is rented or emitted.</exception>
    public RpcParseStatus TryParseRequest(in ReadOnlySequence<byte> utf8, in RpcParseContext context, out RpcEnvelope envelope, out RpcParseError error)
    {
        ThrowIfNoProtocol(in context);
        RpcParseContext allocated = WithExchangeId(context);
        RpcParseStatus ingest = RpcPayloadReader.Read(utf8, _options, RpcDirection.ClientToServer, allocated, out EnvelopeState? state);
        return Complete(ingest, state, allocated, utf8.Length, out envelope, out error);
    }

    /// <summary>
    /// Parses a request payload in place, without copying it, and sets <see cref="RpcEnvelopeFlags.Borrowed"/> (§5.6).
    /// </summary>
    /// <param name="utf8">
    /// The UTF-8 payload. It MUST outlive the envelope and stay unmodified; otherwise the bytes you forward could differ
    /// from the bytes the parser inspected.
    /// </param>
    /// <param name="context">The protocol, transport, exchange id and connection id.</param>
    /// <param name="envelope">The envelope: valid whenever ingest succeeded and the status is neither <see cref="RpcParseStatus.PayloadEmpty"/> nor <see cref="RpcParseStatus.ResourceExhausted"/>, otherwise <c>default</c>. Dispose a valid one.</param>
    /// <param name="error">The payload-level result: status, absolute offset and message index (-1 at payload level).</param>
    /// <returns><c>error.Status</c>.</returns>
    /// <exception cref="ArgumentOutOfRangeException"><c>context.Protocol</c> is <see cref="RpcProtocol.Unknown"/> or not a defined <see cref="RpcProtocol"/> value (§7.1, §20 DR10). Thrown before anything is rented or emitted.</exception>
    public RpcParseStatus TryParseRequestBorrowed(ReadOnlyMemory<byte> utf8, in RpcParseContext context, out RpcEnvelope envelope, out RpcParseError error)
    {
        ThrowIfNoProtocol(in context);
        RpcParseContext allocated = WithExchangeId(context);
        RpcParseStatus ingest = RpcPayloadReader.ReadBorrowed(utf8, _options, RpcDirection.ClientToServer, allocated, out EnvelopeState? state);
        return Complete(ingest, state, allocated, utf8.Length, out envelope, out error);
    }

    /// <summary>
    /// Reads a request body progressively under the ingest time limits, then parses it (§5.6). Allocates nothing after
    /// warm-up: the pooled envelope state is the value-task source (§5.7).
    /// </summary>
    /// <param name="body">The body. It must signal the end with a zero-length read, as HTTP body streams do.</param>
    /// <param name="declaredLength">The declared length, such as <c>Content-Length</c>, or <see langword="null"/>.</param>
    /// <param name="context">The protocol, transport, exchange id and connection id.</param>
    /// <param name="cancellationToken">Your token. Its cancellation is the only outcome that throws (§20 DR1).</param>
    /// <returns>
    /// The result. On ingest success its envelope is valid and you must dispose it; on ingest failure (including
    /// <see cref="RpcParseStatus.PayloadTimeout"/> and <see cref="RpcParseStatus.PayloadAborted"/>), on
    /// <see cref="RpcParseStatus.PayloadEmpty"/> (a whitespace-only or BOM-only body included) and on
    /// <see cref="RpcParseStatus.ResourceExhausted"/> (from ingest or the walk) it is <c>default</c>. Await it exactly
    /// once.
    /// </returns>
    /// <exception cref="ArgumentNullException"><paramref name="body"/> is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentOutOfRangeException">
    /// <paramref name="declaredLength"/> is negative, or <c>context.Protocol</c> is <see cref="RpcProtocol.Unknown"/> or not
    /// a defined <see cref="RpcProtocol"/> value (§7.1, §20 DR10). Thrown synchronously, before anything is rented or emitted.
    /// </exception>
    /// <exception cref="OperationCanceledException">Thrown when awaited, if <paramref name="cancellationToken"/> was cancelled.</exception>
    /// <remarks>
    /// <b>After <see cref="RpcParseStatus.PayloadTimeout"/>.</b> The parser stops reading at the deadline and leaves
    /// the rest of the body unread. A host that keeps connections alive then cannot drain the body: Kestrel, for example,
    /// logs that automatic draining of the request body failed, then closes the connection. The reply still reaches the
    /// client. To end the connection yourself, and avoid the log entry, use either of these:
    /// <list type="bullet">
    /// <item>Send the error reply, complete the response, then abort the connection. In ASP.NET Core:
    /// <c>await context.Response.CompleteAsync();</c> then <c>context.Abort();</c>. The client receives the reply,
    /// then a connection reset.</item>
    /// <item>Give the host its own minimum body data rate, set so that the host ends a stalled body before the limits
    /// in <see cref="Ingest.RpcIngestOptions"/> do (for example, with a shorter grace period). In Kestrel:
    /// <c>KestrelServerLimits.MinRequestBodyDataRate</c>. The body read then fails, so the status is <see cref="RpcParseStatus.PayloadAborted"/> (HTTP 400), not
    /// <c>PayloadTimeout</c>.</item>
    /// </list>
    /// </remarks>
    public ValueTask<RpcParseResult> ParseRequestAsync(Stream body, long? declaredLength, RpcParseContext context, CancellationToken cancellationToken)
    {
        ThrowIfNoProtocol(in context);
        return RpcPayloadReader.ReadAsync(body, declaredLength, _options, RpcDirection.ClientToServer, WithExchangeId(context), this, cancellationToken);
    }

    /// <inheritdoc/>
    RpcParseError IRpcPayloadParseStep.Parse(EnvelopeState state) => Parse(state);

    /// <inheritdoc/>
    void IRpcPayloadParseStep.OnIngestFailed(in RpcParseContext context, RpcParseError error) =>
        RpcParseEvents.IngestFailed(_options.Events, context, error.Status, error.Offset);

    // §7.1 and §20 DR10: the protocol comes from the caller, not the payload, so a missing one is a caller error, not input.
    private static void ThrowIfNoProtocol(in RpcParseContext context)
    {
        if (context.Protocol == RpcProtocol.Unknown || !Enum.IsDefined(context.Protocol))
        {
            throw new ArgumentOutOfRangeException(nameof(context), context.Protocol, "The parse context must name a defined protocol other than Unknown.");
        }
    }

    private static RpcParseContext WithExchangeId(in RpcParseContext context) =>
        context.ExchangeId != 0 ? context : context with { ExchangeId = RpcEventHub.NextExchangeId() };

    private RpcParseStatus Complete(RpcParseStatus ingest, EnvelopeState? state, in RpcParseContext context, long bytes, out RpcEnvelope envelope, out RpcParseError error)
    {
        if (ingest != RpcParseStatus.Success || state is null)
        {
            // §7.1: no envelope after an ingest failure. PayloadTooLarge points at the first byte past the limit, as in
            // the walk; the other ingest statuses have no position. A success without a state cannot happen; it fails closed.
            RpcParseStatus status = ingest != RpcParseStatus.Success ? ingest : RpcParseStatus.ResourceExhausted;
            int offset = status == RpcParseStatus.PayloadTooLarge ? _options.Request.Limits.MaxPayloadBytes : 0;
            envelope = default;
            error = new RpcParseError(status, offset, -1);
            RpcParseEvents.IngestFailed(_options.Events, context, status, bytes);
            return status;
        }

        try
        {
            error = Parse(state);
        }
        catch (Exception)
        {
            // Not input (G5): a library bug or a faulting consumer clock. No handle exists, so the state goes back here.
            Recycle(state);
            throw;
        }

        if (RpcPayloadReader.ReleasesStateAfterWalk(error.Status))
        {
            Recycle(state);
            envelope = default;
            return error.Status;
        }

        envelope = state.CreateEnvelope();
        return error.Status;
    }

    // No handle exists; moving the generation on keeps the released state off every issued generation.
    private static void Recycle(EnvelopeState state)
    {
        Interlocked.Increment(ref state.Generation);
        state.ReleaseAndReturn();
    }

    // The walk and its events. Duration covers the walk only, not ingest, so the sync and stream paths report the same thing.
    private RpcParseError Parse(EnvelopeState state)
    {
        RpcEventHub hub = _options.Events;
        TimeProvider time = _options.Time;
        bool timed = RpcParseEvents.WantsDuration(hub);
        long started = timed ? time.GetTimestamp() : 0;
        RpcParseError error = RpcRequestWalk.Walk(state, _options.Request, _registry);
        TimeSpan duration = timed ? time.GetElapsedTime(started) : TimeSpan.Zero;
        RpcParseEvents.Parsed(hub, state, error, duration);
        return error;
    }
}
