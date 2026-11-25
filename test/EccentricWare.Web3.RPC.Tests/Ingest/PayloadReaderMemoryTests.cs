using System.Buffers;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using EccentricWare.Web3.RPC.Buffers;
using EccentricWare.Web3.RPC.Ingest;
using static EccentricWare.Web3.RPC.Tests.Ingest.IngestTestKit;

namespace EccentricWare.Web3.RPC.Tests.Ingest;

/// <summary>The span, borrowed-memory and sequence sources (§5.6 L450-452).</summary>
[TestClass]
public sealed class PayloadReaderMemoryTests
{
    private const int Limit = 5000;

    [TestMethod]
    public void Span_IsCopiedOnceIntoOneRentedBuffer()
    {
        IngestRecordingPool small = new();
        RpcBufferPool pool = NewPool(small);
        byte[] body = Body(300);

        RpcParseStatus status = RpcPayloadReader.TryRead(body, NewOptions(pool), RpcDirection.ClientToServer, Context, out EnvelopeState? state);

        Assert.AreEqual(RpcParseStatus.Success, status);
        RpcEnvelope envelope = state!.CreateEnvelope();
        Assert.AreEqual("300", small.RequestedText);
        CollectionAssert.AreEqual(body, PayloadOf(envelope));
        Assert.IsFalse(Unsafe.AreSame(ref MemoryMarshal.GetReference(envelope.Slice(new JsonRange(0, 1))), ref body[0]), "the payload is a copy");
        Assert.AreEqual(RpcEnvelopeFlags.None, envelope.Flags);
        Assert.AreEqual(RpcProtocol.Evm, envelope.Protocol);
        Assert.AreEqual(RpcDirection.ClientToServer, envelope.Direction);
        Assert.AreEqual(Context.ExchangeId, envelope.ExchangeId);

        envelope.Dispose();
        small.AssertEveryArrayReturnedOnce();
        Assert.AreEqual(0, pool.OutstandingBytes);
    }

    [TestMethod]
    [DataRow(Limit - 1, RpcParseStatus.Success)]
    [DataRow(Limit, RpcParseStatus.Success)]
    [DataRow(Limit + 1, RpcParseStatus.PayloadTooLarge)]
    [DataRow(0, RpcParseStatus.PayloadEmpty)]
    public void Span_Boundaries(int length, RpcParseStatus expected)
    {
        IngestRecordingPool small = new();
        RpcBufferPool pool = NewPool(small);

        RpcParseStatus status = RpcPayloadReader.TryRead(Body(length), NewOptions(pool, Limit), RpcDirection.ClientToServer, Context, out EnvelopeState? state);

        Assert.AreEqual(expected, status);
        if (expected == RpcParseStatus.Success)
        {
            RpcEnvelope envelope = state!.CreateEnvelope();
            Assert.AreEqual(length, envelope.PayloadLength);
            envelope.Dispose();
        }
        else
        {
            Assert.IsNull(state);
            Assert.IsEmpty(small.Requested, "a refused payload rents nothing");
        }

        small.AssertEveryArrayReturnedOnce();
        Assert.AreEqual(0, pool.OutstandingBytes);
    }

    [TestMethod]
    public void Span_BudgetRefusal_GivesResourceExhausted()
    {
        RpcBufferPool pool = NewPool(budget: 256);

        RpcParseStatus status = RpcPayloadReader.TryRead(Body(300), NewOptions(pool), RpcDirection.ClientToServer, Context, out EnvelopeState? state);

        Assert.AreEqual(RpcParseStatus.ResourceExhausted, status);
        Assert.IsNull(state);
        Assert.AreEqual(0, pool.OutstandingBytes);
        Assert.AreEqual(0, pool.EnvelopeStates.Count, "no state is rented before the buffer");
    }

    [TestMethod]
    public void Direction_SelectsRequestOrResponseLimits()
    {
        RpcOptions options = NewOptions(NewPool(), maxPayloadBytes: 100, responseMaxPayloadBytes: 200);
        byte[] body = Body(150);

        Assert.AreEqual(RpcParseStatus.PayloadTooLarge, RpcPayloadReader.TryRead(body, options, RpcDirection.ClientToServer, Context, out _));
        Assert.AreEqual(RpcParseStatus.Success, RpcPayloadReader.TryRead(body, options, RpcDirection.ServerToClient, Context, out EnvelopeState? state));
        RpcEnvelope envelope = state!.CreateEnvelope();
        Assert.AreEqual(RpcDirection.ServerToClient, envelope.Direction);
        envelope.Dispose();

        Assert.ThrowsExactly<ArgumentOutOfRangeException>(() => RpcPayloadReader.TryRead(body, options, default, Context, out _));
        Assert.ThrowsExactly<ArgumentNullException>(() => RpcPayloadReader.TryRead(body, null!, RpcDirection.ClientToServer, Context, out _));
    }

    [TestMethod]
    public void Borrowed_ArrayBackedMemory_IsReadInPlace()
    {
        IngestRecordingPool small = new();
        RpcBufferPool pool = NewPool(small, budget: 1);
        byte[] backing = Body(400);
        ReadOnlyMemory<byte> memory = backing.AsMemory(7, 300);

        RpcParseStatus status = RpcPayloadReader.TryReadBorrowed(memory, NewOptions(pool), RpcDirection.ClientToServer, Context, out EnvelopeState? state);

        Assert.AreEqual(RpcParseStatus.Success, status);
        RpcEnvelope envelope = state!.CreateEnvelope();
        Assert.AreEqual(RpcEnvelopeFlags.Borrowed, envelope.Flags);
        Assert.AreEqual(300, envelope.PayloadLength);
        Assert.IsTrue(Unsafe.AreSame(ref MemoryMarshal.GetReference(envelope.Slice(new JsonRange(0, 1))), ref backing[7]), "no copy: the envelope reads the caller's array at its offset");
        Assert.IsEmpty(small.Requested, "a borrowed payload rents nothing");

        envelope.Dispose();
        CollectionAssert.AreEqual(Body(400), backing, "disposal neither clears nor returns borrowed memory");
        Assert.IsEmpty(small.Returned);
    }

    [TestMethod]
    public void Borrowed_MemoryWithNoArray_IsReadInPlace()
    {
        using NativeMemoryManager manager = new(Body(300));
        RpcBufferPool pool = NewPool(budget: 1);

        RpcParseStatus status = RpcPayloadReader.TryReadBorrowed(manager.Memory, NewOptions(pool), RpcDirection.ClientToServer, Context, out EnvelopeState? state);

        Assert.AreEqual(RpcParseStatus.Success, status);
        Assert.IsFalse(MemoryMarshal.TryGetArray<byte>(manager.Memory, out _), "the test source has no array");
        RpcEnvelope envelope = state!.CreateEnvelope();
        Assert.AreEqual(RpcEnvelopeFlags.Borrowed, envelope.Flags);
        CollectionAssert.AreEqual(Body(300), PayloadOf(envelope));
        Assert.IsTrue(Unsafe.AreSame(ref MemoryMarshal.GetReference(envelope.Slice(new JsonRange(10, 5))), ref manager.GetSpan()[10]), "no copy");
        Assert.AreEqual(0, pool.OutstandingBytes);

        envelope.Dispose();
        CollectionAssert.AreEqual(Body(300), manager.GetSpan().ToArray(), "disposal leaves borrowed memory alone");
    }

    [TestMethod]
    public void Borrowed_MemoryWithNoArray_UnreadableAfterItsOwnerDisposesIt_FailsClosedWithoutThrowing()
    {
        NativeMemoryManager manager = new(Body(64));
        Assert.AreEqual(RpcParseStatus.Success, RpcPayloadReader.TryReadBorrowed(manager.Memory, NewOptions(NewPool()), RpcDirection.ClientToServer, Context, out EnvelopeState? state));

        // A contract breach by the owner; TryResolve must still never throw (seqlock readers rely on it).
        ((IDisposable)manager).Dispose();

        Assert.IsFalse(state!.TryResolve(new JsonRange(0, 4), out ReadOnlySpan<byte> bytes));
        Assert.IsTrue(bytes.IsEmpty);
        Assert.IsFalse(state.TryResolve(new JsonRange(60, 5), out _), "a range past the end is rejected before the manager is touched");
        state.CreateEnvelope().Dispose();
    }

    [TestMethod]
    [DataRow(Limit - 1, RpcParseStatus.Success)]
    [DataRow(Limit, RpcParseStatus.Success)]
    [DataRow(Limit + 1, RpcParseStatus.PayloadTooLarge)]
    [DataRow(0, RpcParseStatus.PayloadEmpty)]
    public void Borrowed_Boundaries(int length, RpcParseStatus expected)
    {
        RpcParseStatus status = RpcPayloadReader.TryReadBorrowed(Body(length), NewOptions(NewPool(), Limit), RpcDirection.ClientToServer, Context, out EnvelopeState? state);

        Assert.AreEqual(expected, status);
        Assert.AreEqual(expected == RpcParseStatus.Success, state is not null);
        if (state is not null)
        {
            RpcEnvelope envelope = state.CreateEnvelope();
            Assert.AreEqual(length, envelope.PayloadLength);
            envelope.Dispose();
        }
    }

    [TestMethod]
    public void Sequence_SingleSegment_IsCopiedOnce()
    {
        IngestRecordingPool small = new();
        RpcBufferPool pool = NewPool(small);
        byte[] body = Body(500);

        RpcParseStatus status = RpcPayloadReader.TryRead(new ReadOnlySequence<byte>(body), NewOptions(pool), RpcDirection.ClientToServer, Context, out EnvelopeState? state);

        Assert.AreEqual(RpcParseStatus.Success, status);
        RpcEnvelope envelope = state!.CreateEnvelope();
        CollectionAssert.AreEqual(body, PayloadOf(envelope));
        Assert.AreEqual("500", small.RequestedText);
        envelope.Dispose();
        small.AssertEveryArrayReturnedOnce();
    }

    [TestMethod]
    public void Sequence_MultiSegment_IsJoinedInOrder()
    {
        IngestRecordingPool small = new();
        RpcBufferPool pool = NewPool(small);
        byte[] body = Body(Limit);
        ReadOnlySequence<byte> sequence = Segments(body, 1, 999, 0, 2000, Limit - 3000);
        Assert.IsFalse(sequence.IsSingleSegment);

        RpcParseStatus status = RpcPayloadReader.TryRead(sequence, NewOptions(pool, Limit), RpcDirection.ClientToServer, Context, out EnvelopeState? state);

        Assert.AreEqual(RpcParseStatus.Success, status, "exactly the limit is accepted");
        RpcEnvelope envelope = state!.CreateEnvelope();
        CollectionAssert.AreEqual(body, PayloadOf(envelope));
        Assert.AreEqual("5000", small.RequestedText);
        envelope.Dispose();
        small.AssertEveryArrayReturnedOnce();
        Assert.AreEqual(0, pool.OutstandingBytes);
    }

    [TestMethod]
    public void Sequence_Refusals()
    {
        IngestRecordingPool small = new();
        RpcOptions options = NewOptions(NewPool(small), Limit);
        byte[] body = Body(Limit + 1);

        Assert.AreEqual(RpcParseStatus.PayloadTooLarge, RpcPayloadReader.TryRead(Segments(body, 10, Limit - 9), options, RpcDirection.ClientToServer, Context, out EnvelopeState? tooLarge));
        Assert.AreEqual(RpcParseStatus.PayloadEmpty, RpcPayloadReader.TryRead(ReadOnlySequence<byte>.Empty, options, RpcDirection.ClientToServer, Context, out EnvelopeState? empty));
        Assert.AreEqual(RpcParseStatus.PayloadEmpty, RpcPayloadReader.TryRead(Segments([], 0, 0), options, RpcDirection.ClientToServer, Context, out _));
        Assert.IsNull(tooLarge);
        Assert.IsNull(empty);
        Assert.IsEmpty(small.Requested);

        RpcBufferPool tight = NewPool(budget: 100);
        Assert.AreEqual(RpcParseStatus.ResourceExhausted, RpcPayloadReader.TryRead(Segments(Body(300), 100, 200), NewOptions(tight), RpcDirection.ClientToServer, Context, out EnvelopeState? refused));
        Assert.IsNull(refused);
        Assert.AreEqual(0, tight.OutstandingBytes);
    }

    [TestMethod]
    public void SpanSource_AllocatesNothingAfterWarmUp()
    {
        RpcBufferPool pool = NewPool(ArrayPool<byte>.Create(), capacity: 4);
        RpcOptions options = NewOptions(pool);
        byte[] body = Body(200);
        ReadOnlySequence<byte> sequence = Segments(body, 50, 150);
        Cycle(options, body, sequence, 100);

        long before = GC.GetAllocatedBytesForCurrentThread();
        Cycle(options, body, sequence, 1000);
        long allocated = GC.GetAllocatedBytesForCurrentThread() - before;

        Assert.AreEqual(0, allocated);
        Assert.AreEqual(0, pool.OutstandingBytes);
    }

    private static void Cycle(RpcOptions options, byte[] body, ReadOnlySequence<byte> sequence, int iterations)
    {
        for (int i = 0; i < iterations; i++)
        {
            if (RpcPayloadReader.TryRead(body, options, RpcDirection.ClientToServer, Context, out EnvelopeState? a) != RpcParseStatus.Success
                || RpcPayloadReader.TryReadBorrowed(body, options, RpcDirection.ClientToServer, Context, out EnvelopeState? b) != RpcParseStatus.Success
                || RpcPayloadReader.TryRead(sequence, options, RpcDirection.ClientToServer, Context, out EnvelopeState? c) != RpcParseStatus.Success)
            {
                throw new InvalidOperationException("Unexpected status.");
            }

            a!.CreateEnvelope().Dispose();
            b!.CreateEnvelope().Dispose();
            c!.CreateEnvelope().Dispose();
        }
    }

    /// <summary>Splits <paramref name="body"/> into segments of the given lengths, which must sum to its length.</summary>
    internal static ReadOnlySequence<byte> Segments(byte[] body, params int[] lengths)
    {
        Assert.AreEqual(body.Length, lengths.Sum());
        Segment first = new(body.AsMemory(0, lengths[0]), 0);
        Segment last = first;
        int offset = lengths[0];
        foreach (int length in lengths.Skip(1))
        {
            last = last.Append(body.AsMemory(offset, length));
            offset += length;
        }

        return new ReadOnlySequence<byte>(first, 0, last, last.Memory.Length);
    }

    private sealed class Segment : ReadOnlySequenceSegment<byte>
    {
        public Segment(ReadOnlyMemory<byte> memory, long runningIndex)
        {
            Memory = memory;
            RunningIndex = runningIndex;
        }

        public Segment Append(ReadOnlyMemory<byte> memory)
        {
            Segment next = new(memory, RunningIndex + Memory.Length);
            Next = next;
            return next;
        }
    }

    /// <summary>
    /// Memory whose manager does not expose its array (the base <c>TryGetArray</c> returns false), as native or
    /// pipe-owned memory would, so <see cref="MemoryMarshal.TryGetArray{T}(ReadOnlyMemory{T}, out ArraySegment{T})"/> fails.
    /// </summary>
    private sealed class NativeMemoryManager(byte[] contents) : MemoryManager<byte>
    {
        private byte[]? _contents = contents;

        public override Span<byte> GetSpan()
        {
            ObjectDisposedException.ThrowIf(_contents is null, this);
            return _contents;
        }

        public override MemoryHandle Pin(int elementIndex = 0) => throw new NotSupportedException();

        public override void Unpin()
        {
        }

        protected override void Dispose(bool disposing) => _contents = null;
    }
}
