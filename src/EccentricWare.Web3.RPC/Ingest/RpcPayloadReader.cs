using System.Buffers;
using EccentricWare.Web3.RPC.Buffers;
using EccentricWare.Web3.RPC.Parsing;

namespace EccentricWare.Web3.RPC.Ingest;

/// <summary>
/// Turns a payload source into a pooled <see cref="EnvelopeState"/> with the payload attached, or an ingest status
/// (§5.6). Spans and sequences are copied once into a rented buffer; borrowed memory is read in place; streams are read
/// progressively under the time limits in <see cref="RpcIngestOptions"/>.
/// </summary>
/// <remarks>
/// <para>
/// The ingest statuses are <see cref="RpcParseStatus.PayloadEmpty"/> (no bytes), <see cref="RpcParseStatus.PayloadTooLarge"/>
/// (over <c>MaxPayloadBytes</c>), <see cref="RpcParseStatus.PayloadTooLong"/> and <see cref="RpcParseStatus.PayloadTruncated"/>
/// (a stream that disagrees with its declared length), <see cref="RpcParseStatus.PayloadTimeout"/>,
/// <see cref="RpcParseStatus.ResourceExhausted"/> (budget refusal) and <see cref="RpcParseStatus.PayloadAborted"/>.
/// When two apply at once, the lower value wins, as in the walk (§6.8): a declared length of 10 with no body gives
/// <see cref="RpcParseStatus.PayloadEmpty"/>. The stream read stops at the first breach it sees, so a status it never
/// reached does not compete: a declared length of 100 with a 1 MiB body gives <see cref="RpcParseStatus.PayloadTooLong"/>.
/// </para>
/// <para>
/// A whitespace-only or BOM-only body is not empty here; the walk decides what it is. The limits come from
/// <see cref="RpcOptions.Request"/> for <see cref="RpcDirection.ClientToServer"/> and from <see cref="RpcOptions.Response"/>
/// for <see cref="RpcDirection.ServerToClient"/>.
/// </para>
/// </remarks>
internal static class RpcPayloadReader
{
    /// <summary>
    /// Whether a walk that returned <paramref name="status"/> gives a <c>default</c> envelope, with its state released:
    /// <see cref="RpcParseStatus.PayloadEmpty"/> (a whitespace-only or BOM-only body) and
    /// <see cref="RpcParseStatus.ResourceExhausted"/> (the batch id check refused memory), which match the same statuses
    /// from ingest (§5.5, §7.1).
    /// </summary>
    /// <param name="status">The walk's status.</param>
    /// <returns><see langword="true"/> when no envelope may be issued.</returns>
    internal static bool ReleasesStateAfterWalk(RpcParseStatus status) =>
        status is RpcParseStatus.PayloadEmpty or RpcParseStatus.ResourceExhausted;

    /// <summary>Copies <paramref name="utf8"/> once into a buffer rented from the options' pool.</summary>
    /// <param name="utf8">The payload.</param>
    /// <param name="options">The options: pool and limits.</param>
    /// <param name="direction">Request or response; selects the limits.</param>
    /// <param name="context">The parse context, recorded on the state.</param>
    /// <param name="state">The state with the payload attached on <see cref="RpcParseStatus.Success"/>; otherwise <see langword="null"/>.</param>
    /// <returns><see cref="RpcParseStatus.Success"/>, or the ingest status.</returns>
    internal static RpcParseStatus TryRead(ReadOnlySpan<byte> utf8, RpcOptions options, RpcDirection direction, in RpcParseContext context, out EnvelopeState? state)
    {
        RpcParserLimits limits = SelectLimits(options, direction);
        state = null;
        RpcParseStatus status = CheckLength(utf8.Length, limits.MaxPayloadBytes);
        if (status != RpcParseStatus.Success)
        {
            return status;
        }

        if (!options.Pool.TryRent(utf8.Length, out byte[]? array))
        {
            return RpcParseStatus.ResourceExhausted;
        }

        utf8.CopyTo(array);
        state = AttachRented(array, utf8.Length, options, direction, context, limits);
        return RpcParseStatus.Success;
    }

    /// <summary>Copies <paramref name="utf8"/>, single- or multi-segment, once into a buffer rented from the options' pool.</summary>
    /// <param name="utf8">The payload.</param>
    /// <param name="options">The options: pool and limits.</param>
    /// <param name="direction">Request or response; selects the limits.</param>
    /// <param name="context">The parse context, recorded on the state.</param>
    /// <param name="state">The state with the payload attached on <see cref="RpcParseStatus.Success"/>; otherwise <see langword="null"/>.</param>
    /// <returns><see cref="RpcParseStatus.Success"/>, or the ingest status.</returns>
    internal static RpcParseStatus TryRead(in ReadOnlySequence<byte> utf8, RpcOptions options, RpcDirection direction, in RpcParseContext context, out EnvelopeState? state)
    {
        RpcParserLimits limits = SelectLimits(options, direction);
        state = null;
        long length = utf8.Length;
        RpcParseStatus status = CheckLength(length, limits.MaxPayloadBytes);
        if (status != RpcParseStatus.Success)
        {
            return status;
        }

        // CheckLength bounds the length by MaxPayloadBytes, an int.
        int payloadLength = (int)length;
        if (!options.Pool.TryRent(payloadLength, out byte[]? array))
        {
            return RpcParseStatus.ResourceExhausted;
        }

        utf8.CopyTo(array);
        state = AttachRented(array, payloadLength, options, direction, context, limits);
        return RpcParseStatus.Success;
    }

    /// <summary>
    /// Attaches caller-owned memory without copying it and sets <see cref="RpcEnvelopeFlags.Borrowed"/>. The memory must
    /// outlive the envelope and stay unmodified (§5.6). Rents nothing from the budget.
    /// </summary>
    /// <param name="utf8">The payload.</param>
    /// <param name="options">The options: limits.</param>
    /// <param name="direction">Request or response; selects the limits.</param>
    /// <param name="context">The parse context, recorded on the state.</param>
    /// <param name="state">The state with the payload attached on <see cref="RpcParseStatus.Success"/>; otherwise <see langword="null"/>.</param>
    /// <returns><see cref="RpcParseStatus.Success"/>, or the ingest status.</returns>
    internal static RpcParseStatus TryReadBorrowed(ReadOnlyMemory<byte> utf8, RpcOptions options, RpcDirection direction, in RpcParseContext context, out EnvelopeState? state)
    {
        RpcParserLimits limits = SelectLimits(options, direction);
        state = null;
        RpcParseStatus status = CheckLength(utf8.Length, limits.MaxPayloadBytes);
        if (status != RpcParseStatus.Success)
        {
            return status;
        }

        state = EnvelopeState.Rent(options.Pool, direction, context, limits.MaxArenaBytes);
        state.AttachBorrowedPayload(utf8);
        return RpcParseStatus.Success;
    }

    /// <summary>
    /// Reads a body stream progressively (§5.6), then runs <paramref name="parseStep"/> on the payload. Allocates nothing
    /// after warm-up: the pooled state's <see cref="StreamReadOperation"/> is the value-task source (§5.7).
    /// </summary>
    /// <param name="body">The body. It must end the body with a zero-length read and should honour cancellation.</param>
    /// <param name="declaredLength">The declared length, such as <c>Content-Length</c>, or <see langword="null"/>.</param>
    /// <param name="options">The options: pool, limits, ingest settings and clock.</param>
    /// <param name="direction">Request or response; selects the limits.</param>
    /// <param name="context">The parse context, recorded on the state.</param>
    /// <param name="parseStep">The parse step to run after a successful read, and to tell about a failed one.</param>
    /// <param name="cancellationToken">The caller's token. Its cancellation is the only outcome that throws (§20 DR1).</param>
    /// <returns>
    /// On ingest success, the step's outcome with a valid envelope the caller must dispose, except that a step outcome
    /// of <see cref="RpcParseStatus.PayloadEmpty"/> (a whitespace-only or BOM-only body) comes with a <c>default</c>
    /// envelope. On ingest failure, the status with a <c>default</c> envelope (§7.1). Await it exactly once.
    /// </returns>
    /// <exception cref="ArgumentNullException"><paramref name="body"/>, <paramref name="options"/> or <paramref name="parseStep"/> is null.</exception>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="declaredLength"/> is negative, or <paramref name="direction"/> is not defined.</exception>
    /// <exception cref="OperationCanceledException">Thrown when awaited, if <paramref name="cancellationToken"/> was cancelled.</exception>
    internal static ValueTask<RpcParseResult> ReadAsync(
        Stream body,
        long? declaredLength,
        RpcOptions options,
        RpcDirection direction,
        RpcParseContext context,
        IRpcPayloadParseStep parseStep,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(body);
        ArgumentNullException.ThrowIfNull(parseStep);
        if (declaredLength < 0)
        {
            throw new ArgumentOutOfRangeException(nameof(declaredLength), declaredLength, "A declared length cannot be negative.");
        }

        RpcParserLimits limits = SelectLimits(options, direction);
        if (cancellationToken.IsCancellationRequested)
        {
            return ValueTask.FromCanceled<RpcParseResult>(cancellationToken);
        }

        // Refused before any read or rent (§5.6).
        if (declaredLength > limits.MaxPayloadBytes)
        {
            RpcParseError error = new(RpcParseStatus.PayloadTooLarge, 0, -1);
            parseStep.OnIngestFailed(context, error);
            return new ValueTask<RpcParseResult>(new RpcParseResult(default, error));
        }

        EnvelopeState state = EnvelopeState.Rent(options.Pool, direction, context, limits.MaxArenaBytes);
        StreamReadOperation operation = state.StreamRead ??= new StreamReadOperation(state);
        return operation.Start(body, (int?)declaredLength, limits.MaxPayloadBytes, options.Ingest, options.Time, context, parseStep, cancellationToken);
    }

    /// <summary>The length check shared by the in-memory sources.</summary>
    /// <param name="length">The payload length.</param>
    /// <param name="maxPayloadBytes">The limit.</param>
    /// <returns><see cref="RpcParseStatus.Success"/>, <see cref="RpcParseStatus.PayloadEmpty"/> or <see cref="RpcParseStatus.PayloadTooLarge"/>.</returns>
    internal static RpcParseStatus CheckLength(long length, int maxPayloadBytes) =>
        length == 0 ? RpcParseStatus.PayloadEmpty
        : length > maxPayloadBytes ? RpcParseStatus.PayloadTooLarge
        : RpcParseStatus.Success;

    private static RpcParserLimits SelectLimits(RpcOptions options, RpcDirection direction)
    {
        ArgumentNullException.ThrowIfNull(options);
        return direction switch
        {
            RpcDirection.ClientToServer => options.Request.Limits,
            RpcDirection.ServerToClient => options.Response.Limits,
            _ => throw new ArgumentOutOfRangeException(nameof(direction), direction, "The direction must be ClientToServer or ServerToClient."),
        };
    }

    private static EnvelopeState AttachRented(byte[] array, int length, RpcOptions options, RpcDirection direction, in RpcParseContext context, RpcParserLimits limits)
    {
        EnvelopeState state = EnvelopeState.Rent(options.Pool, direction, context, limits.MaxArenaBytes);
        state.AttachRentedPayload(array, length);
        return state;
    }
}
