using System.Runtime.ExceptionServices;
using System.Runtime.InteropServices;
using EccentricWare.Web3.RPC.Fields;
using EccentricWare.Web3.RPC.Ingest;

namespace EccentricWare.Web3.RPC.Buffers;

/// <summary>
/// The pooled state behind an <see cref="RpcEnvelope"/> handle (§5.3): the payload, the arena, the message, field, fact
/// and error-offset tables, and the generation counter that invalidates old handles.
/// </summary>
/// <remarks>
/// <para>
/// <b>Lifetime.</b> <see cref="Rent"/> takes a state from the pool of the given <see cref="RpcBufferPool"/>, or allocates
/// one on a miss. The parser populates it through the internal members below and then calls <see cref="CreateEnvelope"/>.
/// <see cref="RpcEnvelope.Dispose"/> claims the state by a compare-and-swap on <see cref="Generation"/>; the single
/// winner calls <see cref="ReleaseAndReturn"/>. A full pool drops the state and suppresses its finaliser.
/// </para>
/// <para>
/// <b>Lease.</b> Every release claims the state's lease (<c>_lease</c>, in use to released) by compare-and-swap before it
/// touches anything: <see cref="ReleaseAndReturn"/>, called by the winner of the handle's dispose swap or by a recycle,
/// and the finaliser. A second claim on the same lease, which only a bug can cause, is ignored and counted in
/// <see cref="RpcBufferPool.DuplicateStateReleases"/>, so a state is not released or pooled twice for one rent.
/// <see cref="Rent"/> reopens the lease, so the guard holds only until the state is rented again: a duplicate that
/// arrives after that is indistinguishable from the new tenant's release. The callers close that gap themselves: a
/// handle's dispose is a compare-and-swap on its own generation, and a stream read's <c>GetResult</c> claims its
/// recycle against its own value-task version.
/// </para>
/// <para>
/// <b>Finaliser.</b> A rented state that becomes unreachable (a leaked envelope, or a stream read abandoned at its
/// deadline whose stream never completed it) returns its buffers and budget from the finaliser, which claims the lease
/// first and so runs at most once per lease. The finaliser never puts the state back in the pool. A leak is a bug, so it
/// costs one state allocation on a later pool miss. Pooled states are reachable from the pool, so their finaliser never
/// runs in steady state; if the whole pool dies, the lease is already released and it does nothing.
/// </para>
/// <para>
/// <b>Resurrection.</b> A consumer object whose own finaliser disposes the envelope it holds resurrects the state: both
/// were unreachable at the same collection, so the state's finaliser is already queued when the consumer's runs. Pooling
/// that state would let its queued finaliser release the buffers of the next tenant (another thread can rent it at
/// once) and use up the state's only finalisation, stranding the budget of a later real leak. So
/// <see cref="ReleaseAndReturn"/> checks a short weak reference to the state itself: the collector clears it whenever it
/// finds the state unreachable, before finalisers run, so a cleared reference means a finaliser may be queued. Such a
/// state releases its resources, suppresses its finaliser (a queued finaliser whose object was suppressed does not run)
/// and is dropped, never pooled, whichever thread disposes it: the finaliser thread or one a finaliser handed it to.
/// <see cref="Rent"/> applies the same check to a pooled state, which the collector finds unreachable only when its
/// whole pool died with it while a finaliser still parses with that pool.
/// </para>
/// <para>
/// <b>Runtime behaviour relied on.</b> (1) A short weak reference (<see cref="WeakReference{T}"/> created with
/// <c>trackResurrection: false</c>) is cleared by the collection that finds its target unreachable, before the target's
/// finaliser is queued, and a finaliser that resurrects the target does not restore it. (2) <see cref="GC.SuppressFinalize"/>
/// on an object whose finaliser is already queued stops that finaliser from running: the runtime marks the object's header
/// and the finaliser thread checks the mark before each queued call. Both are checked deterministically, with the
/// finaliser thread held so the target's finaliser can only be queued, by
/// <c>EnvelopeLeaseTests.RuntimeAssumptions_ShortWeakReferenceIsClearedAndSuppressStopsAQueuedFinaliser</c> (CoreCLR) and
/// by the Native AOT smoke app. A manual probe on .NET 10.0.15 (a holder whose finaliser suppresses the state it holds,
/// both aged to gen2) also confirmed them on CoreCLR and Native AOT with workstation and server GC. Server GC changes
/// neither property; it can change the order in which queued finalisers run, which the lease makes irrelevant. Should (2)
/// ever fail, the finaliser still finds the lease released and does nothing.
/// </para>
/// <para>
/// <b>Tables.</b> One message, 24 fields and 4 facts live inline (§5.4), so a single call rents only its payload.
/// Larger tables spill to pooled lists, which a state going back to the pool keeps for its next tenant, within the
/// table budget (<see cref="RpcBufferPool.TableRetentionLimit"/>); a dropped or finalised state returns them. The fact
/// table is cleared on return; the offset-only tables are not (§5.5).
/// </para>
/// <para>
/// <b>Threading.</b> One owner populates and reads a state (§4.5). The <c>TryRead*</c> and <see cref="TryResolve"/>
/// members never throw under a concurrent recycle, so the handle's seqlock can call them before its second generation
/// check.
/// </para>
/// <para>
/// <b>Dependencies.</b> The state holds the request walk's scratch (<see cref="Parsing.RequestWalkScratch"/>) and the
/// stream-read operation (<see cref="StreamReadOperation"/>), so a warm state parses and reads a stream without
/// allocating (§5.7). These two references are a deliberate exception to Buffers depending on no higher layer: typing
/// them as an interface or <see cref="object"/> would only move the dependency into a cast at every use.
/// </para>
/// </remarks>
internal sealed class EnvelopeState
{
    /// <summary>Inline field slots (§5.4).</summary>
    internal const int InlineFieldCount = 24;

    /// <summary>Inline fact slots (§5.4).</summary>
    internal const int InlineFactCount = 4;

    /// <summary>The error offset reported for a message that has none recorded.</summary>
    internal const int NoErrorOffset = -1;

    /// <summary>
    /// The handle generation. Only <see cref="RpcEnvelope.Dispose"/> changes it, by compare-and-swap; readers use
    /// <c>Volatile.Read</c> so the 64-bit value cannot tear on 32-bit platforms (§5.3).
    /// </summary>
    internal long Generation;

    private const int LeaseInUse = 0;
    private const int LeaseReleased = 1;

    private readonly RpcBufferPool _pool;
    private readonly RpcArena _arena;

    // A short weak reference to this state: cleared by the collector once it finds the state unreachable (see Resurrection).
    private readonly WeakReference<EnvelopeState> _self;
    private SpillTable<RpcMessage, RpcMessage> _messages;
    private SpillTable<RpcField, InlineFields> _fields;
    private SpillTable<RpcFact, InlineFacts> _facts;
    private SpillTable<int, int> _errorOffsets;
    private SpillTable<bool, bool> _errorInMemberName;

    // LeaseInUse while rented (or new), LeaseReleased once released, pooled, dropped or finalised.
    private int _lease;

    private byte[]? _payloadArray;

    // Borrowed memory with no backing array (MemoryMarshal.TryGetArray failed). Set only while _payloadArray is null.
    private ReadOnlyMemory<byte> _payloadMemory;
    private int _payloadStart;
    private int _payloadLength;
    private bool _payloadOwned;
    private bool _payloadAttached;
    private int _payloadWritten;
    private int _maxArenaBytes;

    private EnvelopeState(RpcBufferPool pool)
    {
        _pool = pool;
        _arena = new RpcArena(pool);
        _self = new WeakReference<EnvelopeState>(this);
        _messages = new(clearOnReset: false, pool);
        _fields = new(clearOnReset: false, pool);
        _facts = new(clearOnReset: true, pool);
        _errorOffsets = new(clearOnReset: false, pool);
        _errorInMemberName = new(clearOnReset: false, pool);
    }

    /// <summary>Returns the buffers of a leaked state; see the class remarks.</summary>
    ~EnvelopeState()
    {
        // A released lease (pooled, dropped, already finalised, or disposed by a consumer finaliser first) has nothing to
        // release, and must not be touched: it may belong to a pool that is being collected with it.
        if (Interlocked.CompareExchange(ref _lease, LeaseReleased, LeaseInUse) != LeaseInUse)
        {
            return;
        }

        // A handle resurrected with this state now fails its generation check instead of reading released buffers, and a
        // later Dispose of it loses the swap and releases nothing.
        Interlocked.Increment(ref Generation);
        Interlocked.Increment(ref _pool.FinalisedEnvelopeStates);
#pragma warning disable CA1031 // An exception escaping a finaliser ends the process; a supplied pool's Return may throw.
        try
        {
            // A stream read the operation gave up on (a stream that ignored cancellation) may still hold its buffer.
            // The stream is unreachable too, since its pending read references this state, so nothing writes into it.
            StreamRead?.ReleaseAbandonedBuffer();
        }
        catch (Exception)
        {
            // As below: the budget is settled in a finally block.
        }

        try
        {
            ReleaseResources(keepTables: false);
        }
        catch (Exception)
        {
            // RpcBufferPool.Return releases the budget charge in a finally block, so the budget is still settled.
        }
#pragma warning restore CA1031
    }

    internal RpcBufferPool Pool => _pool;

    internal RpcArena Arena => _arena;

    internal RpcParseStatus Status { get; set; }

    internal RpcEnvelopeFlags Flags { get; set; }

    internal bool IsBatch { get; set; }

    /// <summary>
    /// Whether the walk was refused memory: a rent the budget refused or the arena limit, anywhere (duplicate sets, arena,
    /// batch id check). It survives a lower status that outranks the refusal and <see cref="ClearMessages"/>, so event
    /// 1006 fires from it, not from the reported statuses (§13.4).
    /// </summary>
    internal bool BudgetRefused { get; private set; }

    /// <summary>The index of the first message in the table whose walk was refused memory, or -1.</summary>
    internal int FirstBudgetRefusedMessage { get; private set; } = -1;

    /// <summary>The number of messages in the table whose walk was refused memory.</summary>
    internal int BudgetRefusedMessages { get; private set; }

    /// <summary>Records a refusal of memory to the walk (§5.5, §13.4 event 1006).</summary>
    internal void RecordBudgetRefusal() => BudgetRefused = true;

    /// <summary>Records that the walk of message <paramref name="index"/>, just added, was refused memory.</summary>
    /// <param name="index">The message index.</param>
    internal void RecordBudgetRefusedMessage(int index)
    {
        BudgetRefused = true;
        if (FirstBudgetRefusedMessage < 0)
        {
            FirstBudgetRefusedMessage = index;
        }

        BudgetRefusedMessages++;
    }

    internal RpcProtocol Protocol { get; private set; }

    internal RpcDirection Direction { get; private set; }

    internal RpcTransportKind Transport { get; private set; }

    internal long ExchangeId { get; private set; }

    /// <summary>The connection id, from the parse context; the parser's events carry it (§13.2).</summary>
    internal long ConnectionId { get; private set; }

    /// <summary>
    /// The registry the walk classified this payload with (§4.6). Method ids are local to a registry, so the correlator
    /// and the merger compare it to reject mixed registries (<c>RegistryMismatch</c>, §10.3). <see langword="null"/>
    /// until a walk runs.
    /// </summary>
    internal Methods.RpcMethodRegistry? Registry { get; set; }

    /// <summary>
    /// The state's stream-read operation (§5.7): the <see cref="System.Threading.Tasks.Sources.IValueTaskSource{TResult}"/>
    /// behind <see cref="RpcPayloadReader.ReadAsync"/>. Created on the first stream read and pooled with the state.
    /// </summary>
    internal StreamReadOperation? StreamRead { get; set; }

    /// <summary>The payload length: the first arena address.</summary>
    internal int PayloadLength => _payloadLength;

    internal int MessageCount => _messages.Count;

    /// <summary>The number of fields across all messages. A new message's <c>FieldStart</c> is this value.</summary>
    internal int FieldCount => _fields.Count;

    internal int FactCount => _facts.Count;

    // Test seam: inline fact storage belongs to the state, not to a pool, so only a direct read shows that disposal
    // zeroes it (§5.5).
    internal ReadOnlySpan<RpcFact> FactStorage => _facts.Snapshot;

    /// <summary>
    /// Takes a state from <paramref name="pool"/>, or allocates one when the pool is empty (§5.3, §20 DR3).
    /// The state holds no payload and no messages until the parser adds them.
    /// </summary>
    /// <param name="pool">The buffer pool. Its state pool supplies the state, and it supplies every buffer.</param>
    /// <param name="direction">The payload's direction.</param>
    /// <param name="context">The parse context: protocol, transport and exchange id.</param>
    /// <param name="maxArenaBytes">The arena limit for this payload (§6.2). It bounds reserved chunk capacity, not committed bytes (see <see cref="RpcArena"/>).</param>
    /// <returns>An empty state.</returns>
    internal static EnvelopeState Rent(RpcBufferPool pool, RpcDirection direction, in RpcParseContext context, int maxArenaBytes)
    {
        ArgumentNullException.ThrowIfNull(pool);
        ArgumentOutOfRangeException.ThrowIfNegative(maxArenaBytes);

        EnvelopeState? state;
        while (true)
        {
            if (!pool.EnvelopeStates.TryRent(out state))
            {
                state = new EnvelopeState(pool);
                break;
            }

            if (state._self.TryGetTarget(out _))
            {
                // The pool hands each state to one renter; Volatile.Write orders the reopened lease before any later claim.
                Volatile.Write(ref state._lease, LeaseInUse);
                break;
            }

            // A pooled state the collector found unreachable: its pool died with it, and a finaliser is renting from that
            // pool. Its own finaliser may be queued, so it must not serve a tenant (see Resurrection); drop it.
            Interlocked.Increment(ref pool.ResurrectedEnvelopeStates);
            state.SuppressFinalizer();
        }

        state.Direction = direction;
        state.Protocol = context.Protocol;
        state.Transport = context.Transport;
        state.ExchangeId = context.ExchangeId;
        state.ConnectionId = context.ConnectionId;
        state._maxArenaBytes = maxArenaBytes;
        state._arena.Configure(0, maxArenaBytes);
        return state;
    }

    /// <summary>
    /// Called by the state pool when it drops this state: its buffers are already back, so the finaliser has nothing to
    /// do. Also disposes the stream-read timer, so a clock that tracks its timers lets the state go.
    /// </summary>
#pragma warning disable CA1816 // The state is not IDisposable; the pool's drop is the point where its finaliser becomes redundant (§5.3).
    internal void SuppressFinalizer()
    {
        GC.SuppressFinalize(this);
        ReturnTables();
#pragma warning disable CA1031 // A supplied clock's timer must not fail the envelope's Dispose or GetResult that dropped this state.
        try
        {
            StreamRead?.DisposeTimer();
        }
        catch (Exception)
        {
            // The state is unreachable once dropped; its timer is idle, so the GC reclaims it either way.
        }
#pragma warning restore CA1031
    }
#pragma warning restore CA1816

    /// <summary>Creates a handle for the current generation. Call it once population is complete.</summary>
    /// <returns>The handle.</returns>
    internal RpcEnvelope CreateEnvelope() => new(this, Volatile.Read(ref Generation));

    /// <summary>
    /// Takes ownership of a payload rented from <see cref="Pool"/>. Disposal returns it, clearing its first
    /// <paramref name="length"/> bytes. Call before any arena use: the arena starts at <paramref name="length"/>.
    /// </summary>
    /// <param name="array">The rented array.</param>
    /// <param name="length">The payload's length, from 0 to the array length.</param>
    /// <param name="writtenLength">
    /// The bytes ingest ever wrote into <paramref name="array"/>, from <paramref name="length"/> to the array length
    /// (for example after an over-read probe). Disposal clears this many. Negative means <paramref name="length"/>.
    /// </param>
    internal void AttachRentedPayload(byte[] array, int length, int writtenLength = -1)
    {
        ArgumentNullException.ThrowIfNull(array);
        if (writtenLength >= 0 && (writtenLength < length || writtenLength > array.Length))
        {
            throw new ArgumentOutOfRangeException(nameof(writtenLength), writtenLength, "The written length must be from the payload length to the array length.");
        }

        AttachPayload(array, 0, length, owned: true);
        if (writtenLength >= 0)
        {
            _payloadWritten = writtenLength;
        }
    }

    /// <summary>
    /// Reads a caller-owned payload in place (§5.6) and sets <see cref="RpcEnvelopeFlags.Borrowed"/>. Disposal neither
    /// clears nor returns it. Call before any arena use.
    /// </summary>
    /// <param name="array">The caller's array.</param>
    /// <param name="start">The payload's first index in <paramref name="array"/>.</param>
    /// <param name="length">The payload's length.</param>
    internal void AttachBorrowedPayload(byte[] array, int start, int length)
    {
        AttachPayload(array, start, length, owned: false);
        Flags |= RpcEnvelopeFlags.Borrowed;
    }

    /// <summary>
    /// Reads caller-owned memory in place (§5.6) and sets <see cref="RpcEnvelopeFlags.Borrowed"/>. When
    /// <see cref="MemoryMarshal.TryGetArray{T}(ReadOnlyMemory{T}, out ArraySegment{T})"/> succeeds, the state keeps the
    /// array and offset, which saves a virtual <c>Span</c> call on every slice; otherwise it keeps the memory itself.
    /// Disposal neither clears nor returns it. Call before any arena use.
    /// </summary>
    /// <param name="memory">The caller's memory. It must outlive the envelope and stay unmodified.</param>
    internal void AttachBorrowedPayload(ReadOnlyMemory<byte> memory)
    {
        if (MemoryMarshal.TryGetArray(memory, out ArraySegment<byte> segment) && segment.Array is not null)
        {
            AttachBorrowedPayload(segment.Array, segment.Offset, segment.Count);
            return;
        }

        ThrowIfPayloadAttached();
        _arena.Configure(memory.Length, _maxArenaBytes);
        _payloadAttached = true;
        _payloadMemory = memory;
        _payloadStart = 0;
        _payloadLength = memory.Length;
        _payloadWritten = 0;
        _payloadOwned = false;
        Flags |= RpcEnvelopeFlags.Borrowed;
    }

    /// <summary>Appends a message. Its fields must already be in the field table.</summary>
    /// <param name="message">The message, built by the walk.</param>
    /// <returns>The message index.</returns>
    /// <exception cref="InvalidOperationException">The message has kind <see cref="RpcMessageKind.Invalid"/> and status <see cref="RpcMessageStatus.Success"/>.</exception>
    internal int AddMessage(in RpcMessage message)
    {
        // default(RpcMessage) reads as a successful message with no flags; publishing one would fail open. Only a walk
        // bug can get here, never input, so the check throws in Release too.
        if (message.Kind == RpcMessageKind.Invalid && message.Status == RpcMessageStatus.Success)
        {
            throw new InvalidOperationException("A message of kind Invalid must carry a failing status.");
        }

        return _messages.Add(message);
    }

    /// <summary>
    /// Removes every message and its error records, for a payload-level failure found after items were walked (a batch
    /// that ends in a syntax error or trailing content): no id may be exposed then (§7.1). Arena data stays until
    /// disposal; no message refers to it any more.
    /// </summary>
    internal void ClearMessages()
    {
        _messages.Reset(keepArray: true);
        _errorOffsets.Reset(keepArray: true);
        _errorInMemberName.Reset(keepArray: true);

        // The refusal itself stays recorded (BudgetRefused); only the per-message records go with the messages.
        FirstBudgetRefusedMessage = -1;
        BudgetRefusedMessages = 0;
    }

    /// <summary>Appends a field. It is the only writer of the table the public field accessors read.</summary>
    /// <param name="field">The field.</param>
    /// <returns>The field's index in the envelope-wide table.</returns>
    // shortcut: the walk records no fields yet and only tests call this, call it from the walk with EVM extraction (§21 P3).
    internal int AddField(in RpcField field) => _fields.Add(field);

    /// <summary>Appends a fact to the cache.</summary>
    /// <param name="fact">The fact.</param>
    /// <returns>The fact's 1-based index for <see cref="RpcField.FactIndex"/>, or 0 when the table is full (65,535 facts).</returns>
    // shortcut: the walk computes no facts yet and only tests call this, call it from the walk with facts (§21 P3).
    internal ushort AddFact(in RpcFact fact)
    {
        if (_facts.Count >= ushort.MaxValue)
        {
            return 0;
        }

        return (ushort)(_facts.Add(fact) + 1);
    }

    /// <summary>Records the absolute error offset of message <paramref name="messageIndex"/>, for <see cref="RpcEnvelope.GetMessageError"/>.</summary>
    /// <param name="messageIndex">The message index, zero or more.</param>
    /// <param name="offset">The absolute payload offset of the fault.</param>
    internal void SetMessageErrorOffset(int messageIndex, int offset)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(messageIndex);
        while (_errorOffsets.Count <= messageIndex)
        {
            _errorOffsets.Add(NoErrorOffset);
        }

        _errorOffsets[messageIndex] = offset;
    }

    /// <summary>
    /// Records that message <paramref name="messageIndex"/>'s <see cref="RpcMessageStatus.InvalidEscape"/> came from a
    /// member name, which maps to -32600; one in a value maps to -32602 (§7.4).
    /// </summary>
    /// <param name="messageIndex">The message index, zero or more.</param>
    internal void SetMessageErrorInMemberName(int messageIndex)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(messageIndex);
        while (_errorInMemberName.Count <= messageIndex)
        {
            _errorInMemberName.Add(false);
        }

        _errorInMemberName[messageIndex] = true;
    }

    /// <summary>Whether message <paramref name="messageIndex"/>'s error came from a member name. Seqlock-safe.</summary>
    /// <param name="messageIndex">The message index.</param>
    /// <returns><see langword="false"/> when nothing was recorded.</returns>
    internal bool IsMessageErrorInMemberName(int messageIndex)
    {
        ReadOnlySpan<bool> storage = _errorInMemberName.Snapshot;
        return (uint)messageIndex < (uint)_errorInMemberName.Count
            && (uint)messageIndex < (uint)storage.Length
            && storage[messageIndex];
    }

    /// <summary>
    /// The request walk's reusable scratch (per-depth duplicate sets, key and depth buffers). It stays with the pooled
    /// state so a warm state walks without allocating; the walk leaves it holding no rented storage.
    /// </summary>
    internal Parsing.RequestWalkScratch? WalkScratch { get; set; }

    /// <summary>Gets a reference to message <paramref name="index"/>, for the owner.</summary>
    /// <param name="index">The message index.</param>
    /// <returns>A reference into the message table.</returns>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="index"/> is outside the table.</exception>
    internal ref RpcMessage GetMessageRef(int index) => ref _messages[index];

    /// <summary>Finds message <paramref name="index"/> without throwing. Seqlock-safe.</summary>
    /// <param name="index">The message index.</param>
    /// <returns>A reference into the message table, or a null reference when the index is out of range.</returns>
    internal ref readonly RpcMessage FindMessage(int index) => ref _messages.Find(index);

    /// <summary>Copies message <paramref name="index"/>. Seqlock-safe.</summary>
    /// <param name="index">The message index.</param>
    /// <param name="message">The copy, or <c>default</c> when the index is out of range.</param>
    /// <returns><see langword="false"/> for an index outside the table (or outside a torn snapshot).</returns>
    internal bool TryReadMessage(int index, out RpcMessage message)
    {
        ReadOnlySpan<RpcMessage> storage = _messages.Snapshot;
        if ((uint)index >= (uint)_messages.Count || (uint)index >= (uint)storage.Length)
        {
            message = default;
            return false;
        }

        message = storage[index];
        return true;
    }

    /// <summary>Gets a message's slice of the field table. Seqlock-safe.</summary>
    /// <param name="fieldStart">The message's <see cref="RpcMessage.FieldStart"/>.</param>
    /// <param name="fieldCount">The message's <see cref="RpcMessage.FieldCount"/>.</param>
    /// <param name="fields">The message's fields, or empty when the slice is outside the table.</param>
    /// <returns><see langword="false"/> when the slice does not fit the table.</returns>
    internal bool TryGetFieldSlice(int fieldStart, int fieldCount, out ReadOnlySpan<RpcField> fields)
    {
        ReadOnlySpan<RpcField> storage = _fields.Snapshot;
        int count = Math.Min(_fields.Count, storage.Length);
        if ((uint)fieldStart > (uint)count || (uint)fieldCount > (uint)(count - fieldStart))
        {
            fields = default;
            return false;
        }

        fields = storage.Slice(fieldStart, fieldCount);
        return true;
    }

    /// <summary>Reads the recorded error offset of message <paramref name="messageIndex"/>. Seqlock-safe.</summary>
    /// <param name="messageIndex">The message index.</param>
    /// <returns>The offset, or <see cref="NoErrorOffset"/> when none is recorded.</returns>
    internal int ReadErrorOffset(int messageIndex)
    {
        ReadOnlySpan<int> storage = _errorOffsets.Snapshot;
        return (uint)messageIndex < (uint)_errorOffsets.Count && (uint)messageIndex < (uint)storage.Length
            ? storage[messageIndex]
            : NoErrorOffset;
    }

    /// <summary>
    /// Maps a range in the unified address space (§5.2) to its bytes: payload ranges below <see cref="PayloadLength"/>,
    /// arena ranges at or above it. Never throws, even under a concurrent recycle.
    /// </summary>
    /// <param name="range">The range.</param>
    /// <param name="bytes">The bytes; empty for an empty range or a rejected one.</param>
    /// <returns>
    /// <see langword="true"/> for an empty range or one inside the payload or inside one arena chunk's committed bytes;
    /// <see langword="false"/> for anything else, including a range that crosses from payload to arena.
    /// </returns>
    internal bool TryResolve(JsonRange range, out ReadOnlySpan<byte> bytes)
    {
        bytes = default;
        int offset = range.Offset;
        int length = range.Length;
        if (length == 0)
        {
            return true;
        }

        if (offset < 0 || length < 0)
        {
            return false;
        }

        // A torn read under a concurrent recycle can pair any of these values, so the sums are computed in 64 bits and
        // checked against the array actually read.
        int payloadLength = _payloadLength;
        long end = (long)offset + length;
        if (end <= payloadLength)
        {
            byte[]? array = _payloadArray;
            if (array is null)
            {
                return TryResolveMemory(offset, length, out bytes);
            }

            long start = (long)_payloadStart + offset;
            if (start < 0 || start + length > array.Length)
            {
                return false;
            }

            bytes = new ReadOnlySpan<byte>(array, (int)start, length);
            return true;
        }

        return offset >= payloadLength && _arena.TryResolve(offset, length, out bytes);
    }

    /// <summary>
    /// Returns every buffer and table, then the state itself to the pool. Only the winner of the dispose
    /// compare-and-swap calls it, after the generation has moved on.
    /// </summary>
    internal void ReleaseAndReturn() => Release(advanceGeneration: false);

    /// <summary>
    /// Releases a state no handle was issued for (an ingest or walk outcome without an envelope, §7.1): moves the
    /// generation on, so released state never matches an issued generation, then releases and returns it as
    /// <see cref="ReleaseAndReturn"/> does. A repeat call on the same lease does nothing (see Lease in the remarks).
    /// </summary>
    internal void Recycle() => Release(advanceGeneration: true);

    private void Release(bool advanceGeneration)
    {
        if (Interlocked.CompareExchange(ref _lease, LeaseReleased, LeaseInUse) != LeaseInUse)
        {
            // A second release of the same lease (see Lease in the class remarks): releasing or pooling again would hand
            // one state to two tenants, and moving the generation again could invalidate the next tenant's handle.
            Interlocked.Increment(ref _pool.DuplicateStateReleases);
            return;
        }

        if (advanceGeneration)
        {
            Interlocked.Increment(ref Generation);
        }

        try
        {
            ReleaseResources(keepTables: true);
        }
        catch
        {
            // After a throwing return the state is left for the GC, as before; its kept tables go back first so their
            // budget charge is not stranded. The finaliser finds the lease released and does nothing.
            ReturnTables();
            throw;
        }

        if (!_self.TryGetTarget(out _))
        {
            // Found unreachable since it was created: a consumer finaliser resurrected it (see Resurrection).
            Interlocked.Increment(ref _pool.ResurrectedEnvelopeStates);
            SuppressFinalizer();
            return;
        }

        _pool.EnvelopeStates.Return(this);
    }

    /// <summary>Returns every kept table array to the array pool and releases its table-budget charge.</summary>
    private void ReturnTables()
    {
        _messages.Reset(keepArray: false);
        _fields.Reset(keepArray: false);
        _facts.Reset(keepArray: false);
        _errorOffsets.Reset(keepArray: false);
        _errorInMemberName.Reset(keepArray: false);
#pragma warning disable CA1031 // The arena holds no chunks here; only its table goes back, which cannot reach a supplied pool.
        try
        {
            _arena.Release(keepTable: false);
        }
        catch (Exception)
        {
            // Unreachable: the chunks were returned (or detached) before the table.
        }
#pragma warning restore CA1031
    }

    private void AttachPayload(byte[] array, int start, int length, bool owned)
    {
        ArgumentNullException.ThrowIfNull(array);
        if ((uint)start > (uint)array.Length || (uint)length > (uint)(array.Length - start))
        {
            throw new ArgumentOutOfRangeException(nameof(length), length, "The payload must lie inside the array.");
        }

        ThrowIfPayloadAttached();
        _arena.Configure(length, _maxArenaBytes);
        _payloadAttached = true;
        _payloadArray = array;
        _payloadStart = start;
        _payloadLength = length;
        _payloadWritten = length;
        _payloadOwned = owned;
    }

    private void ThrowIfPayloadAttached()
    {
        if (_payloadAttached)
        {
            throw new InvalidOperationException("The state already holds a payload.");
        }
    }

    private bool TryResolveMemory(int offset, int length, out ReadOnlySpan<byte> bytes)
    {
        // A torn copy under a concurrent recycle can pair one tenant's manager with another's bounds, and a manager its
        // owner disposed too early can throw from GetSpan. Either way the range is unreadable, and TryResolve never throws.
        ReadOnlyMemory<byte> memory = _payloadMemory;
        if ((long)offset + length > memory.Length)
        {
            bytes = default;
            return false;
        }

#pragma warning disable CA1031 // See above: any failure here means the range cannot be resolved.
        try
        {
            bytes = memory.Span.Slice(offset, length);
            return true;
        }
        catch (Exception)
        {
            bytes = default;
            return false;
        }
#pragma warning restore CA1031
    }

    private void ReleaseResources(bool keepTables)
    {
        // Each buffer is detached before its return, and every buffer is attempted even if a supplied pool throws, so
        // no budget stays charged and nothing is returned twice. The first exception is rethrown at the end.
        Exception? first = null;
        byte[]? payload = _payloadArray;
        bool owned = _payloadOwned;
        int written = _payloadWritten;
        _payloadArray = null;
        _payloadMemory = default;
        _payloadAttached = false;
        _payloadOwned = false;
        _payloadStart = 0;
        _payloadLength = 0;
        _payloadWritten = 0;
#pragma warning disable CA1031 // Collected and rethrown below, after every buffer is back.
        if (owned)
        {
            try
            {
                _pool.Return(payload, written);
            }
            catch (Exception ex)
            {
                first = ex;
            }
        }

        try
        {
            _arena.Release(keepTables);
        }
        catch (Exception ex)
        {
            first ??= ex;
        }
#pragma warning restore CA1031

        _messages.Reset(keepTables);
        _fields.Reset(keepTables);
        _facts.Reset(keepTables);
        _errorOffsets.Reset(keepTables);
        _errorInMemberName.Reset(keepTables);

        Status = default;
        Flags = default;
        IsBatch = false;
        BudgetRefused = false;
        FirstBudgetRefusedMessage = -1;
        BudgetRefusedMessages = 0;
        Protocol = default;
        Direction = default;
        Transport = default;
        ExchangeId = 0;
        ConnectionId = 0;
        Registry = null;
        _maxArenaBytes = 0;
        if (first is not null)
        {
            ExceptionDispatchInfo.Throw(first);
        }
    }
}
