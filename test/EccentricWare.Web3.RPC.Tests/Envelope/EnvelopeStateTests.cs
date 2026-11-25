using EccentricWare.Web3.RPC.Buffers;
using EccentricWare.Web3.RPC.Fields;
using EccentricWare.Web3.RPC.Tests.Buffers;
using static EccentricWare.Web3.RPC.Tests.Envelope.EnvelopeTestKit;

namespace EccentricWare.Web3.RPC.Tests.Envelope;

/// <summary>Inline storage, spill boundaries, table hygiene and state pooling (§5.3, §5.4, §5.5).</summary>
[TestClass]
public sealed class EnvelopeStateTests
{
    [TestMethod]
    public void SingleMessage_RentsOnlyItsPayload()
    {
        RecordingArrayPool<byte> recording = new();
        RpcBufferPool pool = NewPool(smallPool: recording);
        EnvelopeState state = Rent(pool, SinglePayload);

        // The inline maxima: 1 message, 24 fields, 4 facts, and an error offset for message 0.
        for (int i = 0; i < EnvelopeState.InlineFieldCount; i++)
        {
            state.AddField(Field(ToField, new JsonRange(i, 1), (byte)i));
        }

        for (int i = 0; i < EnvelopeState.InlineFactCount; i++)
        {
            Assert.AreEqual(i + 1, state.AddFact(RpcFact.FromUInt64((ulong)i)));
        }

        state.AddMessage(Message(fieldCount: EnvelopeState.InlineFieldCount, status: RpcMessageStatus.InvalidId));
        state.SetMessageErrorOffset(0, 9);
        RpcEnvelope envelope = state.CreateEnvelope();
        Assert.AreEqual(EnvelopeState.InlineFieldCount, envelope.GetFields(0).Length);
        Assert.AreEqual((RpcMessageStatus.InvalidId, 9), envelope.GetMessageError(0));

        Assert.AreEqual(1, recording.RentCount, "only the payload comes from the byte pool");
        Assert.IsFalse(state.AnyTableSpilled, "no table rents an array");
        Assert.AreEqual(0, state.Arena.ChunkCount);
        envelope.Dispose();
        Assert.AreEqual(0, pool.OutstandingBytes);
    }

    [TestMethod]
    public void AddMessage_ZeroedMessage_Throws()
    {
        RpcBufferPool pool = NewPool();
        EnvelopeState state = Rent(pool, SinglePayload);

        Assert.ThrowsExactly<InvalidOperationException>(() => state.AddMessage(default));
        Assert.ThrowsExactly<InvalidOperationException>(() => state.AddMessage(Message(kind: RpcMessageKind.Invalid)));
        Assert.AreEqual(0, state.MessageCount, "a refused message is not stored");
        Assert.AreEqual(0, state.AddMessage(Message(kind: RpcMessageKind.Invalid, status: RpcMessageStatus.NotAnObject)));
        state.CreateEnvelope().Dispose();
    }

    [TestMethod]
    public void RentedPayload_WrittenLength_IsClearedOnDispose()
    {
        RecordingArrayPool<byte> recording = new();
        RpcBufferPool pool = NewPool(smallPool: recording, poison: false);
        EnvelopeState state = EnvelopeState.Rent(pool, RpcDirection.ClientToServer, Context, DefaultMaxArenaBytes);
        Assert.IsTrue(pool.TryRent(64, out byte[]? array));
        array.AsSpan(0, 40).Fill(0x33);

        state.AttachRentedPayload(array, length: 30, writtenLength: 40);
        Assert.AreEqual(30, state.CreateEnvelope().PayloadLength);
        Assert.AreEqual(40, state.PayloadWrittenLength);
        state.CreateEnvelope().Dispose();

        BufferAssert.All(recording.Returns[0].Snapshot.AsSpan(0, 40), 0, "bytes past the payload that ingest wrote are cleared too");
    }

    [TestMethod]
    [DataRow(29)]
    [DataRow(65)]
    public void RentedPayload_InvalidWrittenLength_Throws(int writtenLength)
    {
        RpcBufferPool pool = NewPool();
        EnvelopeState state = EnvelopeState.Rent(pool, RpcDirection.ClientToServer, Context, DefaultMaxArenaBytes);
        Assert.IsTrue(pool.TryRent(64, out byte[]? array));

        Assert.ThrowsExactly<ArgumentOutOfRangeException>(() => state.AttachRentedPayload(array, 30, writtenLength));
        pool.Return(array, 64);
        state.CreateEnvelope().Dispose();
        Assert.AreEqual(0, pool.OutstandingBytes, "the refused payload stays the caller's to return");
    }

    [TestMethod]
    public void EachTable_SpillsOnePastItsInlineCapacity()
    {
        RpcBufferPool pool = NewPool();
        AssertSpillsAfter(pool, EnvelopeState.InlineFieldCount, (s, i) => s.AddField(Field(ToField, new JsonRange(i, 1))), "fields");
        AssertSpillsAfter(pool, 1, (s, _) => s.AddMessage(Message()), "messages");
        AssertSpillsAfter(pool, EnvelopeState.InlineFactCount, (s, _) => s.AddFact(default), "facts");
        AssertSpillsAfter(pool, 1, (s, i) => s.SetMessageErrorOffset(i, 1), "error offsets");
        Assert.AreEqual(0, pool.OutstandingBytes);
    }

    [TestMethod]
    public void Facts_AreOneBasedAndReadBack()
    {
        RpcBufferPool pool = NewPool();
        EnvelopeState state = Rent(pool, SinglePayload);
        for (ulong i = 0; i < 10; i++)
        {
            Assert.AreEqual(i + 1, (ulong)state.AddFact(RpcFact.FromUInt64(i * 3)));
        }

        Assert.IsFalse(state.TryReadFact(0, out _), "0 means no fact (§5.4)");
        Assert.IsTrue(state.TryReadFact(1, out RpcFact first));
        Assert.AreEqual(RpcFactKind.UInt64, first.Kind);
        Assert.IsTrue(state.TryReadFact(10, out _));
        Assert.IsFalse(state.TryReadFact(11, out _));
        state.CreateEnvelope().Dispose();
    }

    [TestMethod]
    public void DisposedState_HoldsNoFactBytes()
    {
        RpcBufferPool pool = NewPool(capacity: 1);
        EnvelopeState state = Rent(pool, SinglePayload);
        for (int i = 0; i < EnvelopeState.InlineFactCount; i++)
        {
            _ = state.AddFact(RpcFact.FromUInt64(ulong.MaxValue));
        }

        state.CreateEnvelope().Dispose();

        Assert.IsFalse(state.AnyTableSpilled);
        Assert.AreEqual(EnvelopeState.InlineFactCount, state.FactStorage.Length);
        Assert.AreEqual(-1, System.Runtime.InteropServices.MemoryMarshal.AsBytes(state.FactStorage).IndexOfAnyExcept((byte)0), "inline facts are zeroed on dispose");
    }

    [TestMethod]
    public void FactTable_IsClearedOnReset_OffsetTablesAreNot()
    {
        // §5.5: fact tables are cleared; message, field, error-offset and chunk tables hold only offsets.
        SpillTable<RpcFact, InlineFacts> facts = new(clearOnReset: true);
        SpillTable<RpcField, InlineFields> fields = new(clearOnReset: false);
        _ = facts.Add(RpcFact.FromUInt64(0xFFFF_FFFF_FFFF_FFFF));
        _ = fields.Add(Field(ToField, new JsonRange(7, 7)));

        facts.Reset();
        fields.Reset();

        Assert.AreEqual(0, facts.Count);
        Assert.AreEqual(0, fields.Count);
        foreach (RpcFact fact in facts.Snapshot)
        {
            Assert.AreEqual(RpcFactKind.None, fact.Kind);
        }

        Assert.AreEqual(new JsonRange(7, 7), fields.Snapshot[0].Range, "offset tables keep stale slots; Count hides them");
    }

    [TestMethod]
    public void FactTable_SpillClearsTheInlineCopy()
    {
        SpillTable<RpcFact, InlineFacts> facts = new(clearOnReset: true);
        for (int i = 0; i <= EnvelopeState.InlineFactCount; i++)
        {
            _ = facts.Add(RpcFact.FromUInt64(1));
        }

        Assert.IsTrue(facts.IsSpilled);
        Assert.AreEqual(EnvelopeState.InlineFactCount + 1, facts.Count);
        Assert.AreEqual(RpcFactKind.UInt64, facts[EnvelopeState.InlineFactCount].Kind);
        facts.Reset();
        Assert.IsFalse(facts.IsSpilled);
        Assert.AreEqual(SpillTable<RpcFact, InlineFacts>.InlineCapacity, facts.Snapshot.Length);
        foreach (RpcFact fact in facts.Snapshot)
        {
            Assert.AreEqual(RpcFactKind.None, fact.Kind);
        }
    }

    [TestMethod]
    public void SpillTable_IndexerRejectsOutOfRange()
    {
        SpillTable<int, int> table = new(clearOnReset: false);
        _ = table.Add(5);

        Assert.AreEqual(5, table[0]);
        Assert.AreEqual(1, SpillTable<int, int>.InlineCapacity);
        Assert.AreEqual(24, SpillTable<RpcField, InlineFields>.InlineCapacity);
        Assert.AreEqual(4, SpillTable<RpcFact, InlineFacts>.InlineCapacity);
        try
        {
            _ = table[1];
            Assert.Fail("Expected ArgumentOutOfRangeException.");
        }
        catch (ArgumentOutOfRangeException)
        {
        }
    }

    [TestMethod]
    public void DisposedState_GoesBackToItsPoolAndIsReused()
    {
        RpcBufferPool pool = NewPool(capacity: 2);
        EnvelopeState first = PopulateSingle(pool);
        first.CreateEnvelope().Dispose();

        EnvelopeState second = PopulateSingle(pool);

        Assert.AreSame(first, second);
        Assert.AreSame(pool, second.Pool);
        second.CreateEnvelope().Dispose();
        Assert.AreEqual(1, pool.EnvelopeStates.Count);
    }

    [TestMethod]
    public void FullStatePool_DropsTheExtraState()
    {
        RpcBufferPool pool = NewPool(capacity: 1);
        RpcEnvelope first = CreateSingle(pool);
        RpcEnvelope second = CreateSingle(pool);

        first.Dispose();
        second.Dispose();

        Assert.AreEqual(1, pool.EnvelopeStates.Count);
        Assert.AreEqual(0, pool.OutstandingBytes, "the dropped state's buffers are back too");
    }

    [TestMethod]
    public void StatePools_ArePerBufferPool()
    {
        RpcBufferPool a = NewPool();
        RpcBufferPool b = NewPool();
        EnvelopeState fromA = PopulateSingle(a);
        fromA.CreateEnvelope().Dispose();

        EnvelopeState fromB = PopulateSingle(b);

        Assert.AreNotSame(fromA, fromB);
        Assert.AreSame(b, fromB.Pool);
        fromB.CreateEnvelope().Dispose();
        Assert.AreSame(a.EnvelopeStates, a.EnvelopeStates, "created once");
        Assert.AreEqual(a.EnvelopeStateCapacity, a.EnvelopeStates.Capacity);
    }

    [TestMethod]
    public void BudgetRefusalForThePayload_LeavesTheStateDisposable()
    {
        RpcBufferPool pool = NewPool(budget: 8);
        EnvelopeState state = EnvelopeState.Rent(pool, RpcDirection.ClientToServer, Context, DefaultMaxArenaBytes);

        Assert.IsFalse(pool.TryRent(SinglePayload.Length, out _));
        state.CreateEnvelope().Dispose();

        Assert.AreEqual(0, pool.OutstandingBytes);
        Assert.AreEqual(1, pool.EnvelopeStates.Count);
    }

    private static void AssertSpillsAfter(RpcBufferPool pool, int inlineCapacity, Action<EnvelopeState, int> add, string table)
    {
        EnvelopeState state = Rent(pool, SinglePayload);
        for (int i = 0; i < inlineCapacity; i++)
        {
            add(state, i);
        }

        Assert.IsFalse(state.AnyTableSpilled, $"{table}: spilled at the inline capacity");
        add(state, inlineCapacity);
        Assert.IsTrue(state.AnyTableSpilled, $"{table}: did not spill one past the inline capacity");
        state.CreateEnvelope().Dispose();
    }
}
