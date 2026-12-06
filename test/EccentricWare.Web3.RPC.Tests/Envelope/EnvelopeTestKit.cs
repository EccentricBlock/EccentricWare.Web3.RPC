using System.Buffers;
using System.Collections.Concurrent;
using System.Text;
using EccentricWare.Web3.RPC.Buffers;
using EccentricWare.Web3.RPC.Fields;

namespace EccentricWare.Web3.RPC.Tests.Envelope;

/// <summary>
/// Builds envelopes through the internal population API, standing in for the parser walk, which does not exist yet.
/// </summary>
internal static class EnvelopeTestKit
{
    public const int DefaultMaxArenaBytes = 8 << 20;

    public static readonly RpcParseContext Context = new(RpcProtocol.Evm, RpcTransportKind.Http, ExchangeId: 42, ConnectionId: 7);
    public static readonly RpcFieldId CallObjectField = new(RpcProtocol.Evm, 1);
    public static readonly RpcFieldId BlockTagField = new(RpcProtocol.Evm, 2);
    public static readonly RpcFieldId ToField = new(RpcProtocol.Evm, 3);
    public static readonly RpcFieldId AbsentField = new(RpcProtocol.Evm, 63);

    /// <summary>An <c>eth_call</c> request. Ranges into it come from <see cref="RangeOf"/>.</summary>
    public static readonly byte[] SinglePayload =
        """{"jsonrpc":"2.0","id":42,"method":"eth_call","params":[{"to":"0x01"},"latest"]}"""u8.ToArray();

    // Precomputed so that populating an envelope allocates nothing in the allocation tests.
    private static readonly JsonRange CallObjectRange = RangeOf(SinglePayload, """{"to":"0x01"}""");
    private static readonly JsonRange ToRange = RangeOf(SinglePayload, "\"0x01\"");
    private static readonly JsonRange BlockTagRange = RangeOf(SinglePayload, "\"latest\"");
    private static readonly JsonRange MethodRange = RangeOf(SinglePayload, "eth_call");
    private static readonly JsonRange IdRange = RangeOf(SinglePayload, "42");

    public static RpcBufferPool NewPool(ArrayPool<byte>? smallPool = null, long budget = long.MaxValue, int capacity = 8, bool poison = true) =>
        new(poisonReturnedBuffers: poison, smallPool: smallPool, maxOutstandingBytes: budget, envelopeStateCapacity: capacity);

    /// <summary>Rents a state and gives it a copy of <paramref name="payload"/> rented from <paramref name="pool"/>.</summary>
    public static EnvelopeState Rent(RpcBufferPool pool, ReadOnlySpan<byte> payload, int maxArenaBytes = DefaultMaxArenaBytes, RpcParseContext? context = null)
    {
        EnvelopeState state = EnvelopeState.Rent(pool, RpcDirection.ClientToServer, context ?? Context, maxArenaBytes);
        if (!pool.TryRent(payload.Length, out byte[]? array))
        {
            throw new InvalidOperationException("The payload rent was refused.");
        }

        payload.CopyTo(array);
        state.AttachRentedPayload(array, payload.Length);
        return state;
    }

    public static JsonRange RangeOf(ReadOnlySpan<byte> payload, string text)
    {
        int index = payload.IndexOf(Encoding.UTF8.GetBytes(text));
        if (index < 0)
        {
            throw new ArgumentException($"'{text}' is not in the payload.", nameof(text));
        }

        return new JsonRange(index, Encoding.UTF8.GetByteCount(text));
    }

    public static RpcMessage Message(
        JsonRange range = default,
        JsonRange method = default,
        JsonRange id = default,
        RpcIdKind idKind = RpcIdKind.None,
        int fieldStart = 0,
        int fieldCount = 0,
        int errorCode = 0,
        RpcMessageKind kind = RpcMessageKind.Request,
        RpcMessageStatus status = RpcMessageStatus.Success) =>
        new(range, method, default, id, 0, RpcMessageFlags.None, fieldStart, errorCode, default, default, (ushort)fieldCount, kind, idKind, default, default, default, default, default, status);

    public static RpcField Field(RpcFieldId id, JsonRange range, byte paramIndex = RpcField.NotPositional) =>
        new(range, id, RpcFieldFlags.None, 0, paramIndex, default);

    /// <summary>Populates <see cref="SinglePayload"/> as the walk would: one message, three fields.</summary>
    public static EnvelopeState PopulateSingle(RpcBufferPool pool)
    {
        EnvelopeState state = Rent(pool, SinglePayload);
        int fieldStart = state.FieldCount;
        state.AddField(Field(CallObjectField, CallObjectRange, paramIndex: 0));
        state.AddField(Field(ToField, ToRange));
        state.AddField(Field(BlockTagField, BlockTagRange, paramIndex: 1));
        state.AddMessage(Message(
            range: new JsonRange(0, SinglePayload.Length),
            method: MethodRange,
            id: IdRange,
            idKind: RpcIdKind.Integer,
            fieldStart: fieldStart,
            fieldCount: 3));
        return state;
    }

    public static RpcEnvelope CreateSingle(RpcBufferPool pool) => PopulateSingle(pool).CreateEnvelope();

    /// <summary>Copies <paramref name="bytes"/> into the arena, as an unescape that keeps every reserved byte does.</summary>
    public static RpcMessageStatus Append(this RpcArena arena, ReadOnlySpan<byte> bytes, out JsonRange range)
    {
        RpcMessageStatus status = arena.Reserve(bytes.Length, out Span<byte> destination);
        if (status != RpcMessageStatus.Success)
        {
            range = default;
            return status;
        }

        bytes.CopyTo(destination);
        range = arena.Commit(bytes.Length);
        return status;
    }
}

/// <summary>
/// An array pool that tracks every array between rent and return, so a test can prove each rent is returned exactly
/// once even when arrays are reused. Storage comes from a private configurable pool.
/// </summary>
internal sealed class TrackingArrayPool : ArrayPool<byte>
{
    private readonly ArrayPool<byte> _inner = Create(1 << 20, 4096);
    private readonly ConcurrentDictionary<byte[], byte> _outstanding = new(ReferenceEqualityComparer.Instance);
    private long _rents;
    private long _returns;
    private long _violations;

    public long Rents => Interlocked.Read(ref _rents);

    public long Returns => Interlocked.Read(ref _returns);

    /// <summary>Arrays handed out while still outstanding, plus returns of arrays that were not outstanding.</summary>
    public long Violations => Interlocked.Read(ref _violations);

    public int Outstanding => _outstanding.Count;

    public override byte[] Rent(int minimumLength)
    {
        byte[] array = _inner.Rent(minimumLength);
        if (!_outstanding.TryAdd(array, 0))
        {
            Interlocked.Increment(ref _violations);
        }

        Interlocked.Increment(ref _rents);
        return array;
    }

    public override void Return(byte[] array, bool clearArray = false)
    {
        // Removed before the hand-back, so a racing renter of the same array cannot see it as still outstanding.
        if (!_outstanding.TryRemove(array, out _))
        {
            Interlocked.Increment(ref _violations);
        }

        Interlocked.Increment(ref _returns);
        _inner.Return(array, clearArray);
    }
}

/// <summary>An <see cref="IBufferWriter{T}"/> that runs caller code inside <see cref="GetSpan"/>, as a re-entrant writer can.</summary>
internal sealed class ReentrantWriter(Action onGetSpan, int bufferLength = 256) : IBufferWriter<byte>
{
    public byte[] Buffer { get; } = new byte[bufferLength];

    public int GetSpanCalls { get; private set; }

    public int Advanced { get; private set; }

    public void Advance(int count) => Advanced += count;

    public Memory<byte> GetMemory(int sizeHint = 0) => Buffer;

    public Span<byte> GetSpan(int sizeHint = 0)
    {
        GetSpanCalls++;
        onGetSpan();
        return Buffer;
    }
}

/// <summary>An <see cref="IBufferWriter{T}"/> that breaks its contract by returning a span shorter than asked.</summary>
internal sealed class ShortSpanWriter : IBufferWriter<byte>
{
    private readonly byte[] _buffer = new byte[2];

    public int Advanced { get; private set; }

    public void Advance(int count) => Advanced += count;

    public Memory<byte> GetMemory(int sizeHint = 0) => _buffer;

    public Span<byte> GetSpan(int sizeHint = 0) => _buffer;
}
