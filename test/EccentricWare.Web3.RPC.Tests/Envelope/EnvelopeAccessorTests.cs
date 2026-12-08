using System.Buffers;
using System.Text;
using EccentricWare.Web3.RPC.Buffers;
using EccentricWare.Web3.RPC.Fields;
using EccentricWare.Web3.RPC.Tests.Buffers;
using EccentricWare.Web3.RPC.Writing;
using static EccentricWare.Web3.RPC.Tests.Envelope.EnvelopeTestKit;

namespace EccentricWare.Web3.RPC.Tests.Envelope;

/// <summary>The P1 members of §7.2 over populated state: normal, boundary and invalid inputs.</summary>
[TestClass]
public sealed class EnvelopeAccessorTests
{
    [TestMethod]
    public void EnvelopeLevelMembers_ReportWhatWasStored()
    {
        RpcBufferPool pool = NewPool();
        EnvelopeState state = PopulateSingle(pool);
        state.Status = RpcParseStatus.TrailingContent;
        state.Flags = RpcEnvelopeFlags.BomStripped | RpcEnvelopeFlags.ContentTypeUnexpected;
        state.IsBatch = true;
        using RpcEnvelope envelope = state.CreateEnvelope();

        Assert.AreEqual(RpcParseStatus.TrailingContent, envelope.Status);
        Assert.AreEqual(RpcEnvelopeFlags.BomStripped | RpcEnvelopeFlags.ContentTypeUnexpected, envelope.Flags);
        Assert.AreEqual(RpcProtocol.Evm, envelope.Protocol);
        Assert.AreEqual(RpcDirection.ClientToServer, envelope.Direction);
        Assert.AreEqual(RpcTransportKind.Http, envelope.Transport);
        Assert.AreEqual(42, envelope.ExchangeId);
        Assert.IsTrue(envelope.IsBatch);
        Assert.AreEqual(1, envelope.Count);
        Assert.AreEqual(SinglePayload.Length, envelope.PayloadLength);
    }

    [TestMethod]
    public void Indexer_ReturnsTheStoredMessageByValue()
    {
        RpcBufferPool pool = NewPool();
        RpcEnvelope envelope = CreateSingle(pool);

        RpcMessage message = envelope[0];
        envelope.Dispose();

        // The copy survives disposal (§7.2).
        Assert.AreEqual(RpcMessageKind.Request, message.Kind);
        Assert.AreEqual(RpcIdKind.Integer, message.IdKind);
        Assert.AreEqual(RangeOf(SinglePayload, "eth_call"), message.MethodRange);
        Assert.AreEqual(3, message.FieldCount);
    }

    [TestMethod]
    [DataRow(-1)]
    [DataRow(1)]
    [DataRow(int.MaxValue)]
    [DataRow(int.MinValue)]
    public void Indexer_OutOfRange_Throws(int index)
    {
        using RpcEnvelope envelope = CreateSingle(NewPool());

        Assert.ThrowsExactly<ArgumentOutOfRangeException>(() => _ = envelope[index]);
        Assert.ThrowsExactly<ArgumentOutOfRangeException>(() => _ = envelope.GetRef(index).Kind);
        Assert.ThrowsExactly<ArgumentOutOfRangeException>(() => _ = envelope.GetMessageError(index));
        Assert.ThrowsExactly<ArgumentOutOfRangeException>(() => _ = envelope.GetFields(index).Length);
        Assert.ThrowsExactly<ArgumentOutOfRangeException>(() => _ = envelope.TryGetField(index, ToField, out _));
        Assert.ThrowsExactly<ArgumentOutOfRangeException>(() => _ = envelope.TryGetParam(index, 0, out _));
        Assert.ThrowsExactly<ArgumentOutOfRangeException>(() => _ = envelope.GetMethodName(index).Length);
        Assert.ThrowsExactly<ArgumentOutOfRangeException>(() => _ = envelope.GetIdToken(index).Length);
        Assert.ThrowsExactly<ArgumentOutOfRangeException>(() => _ = envelope.TryGetIdInt64(index, out _));
    }

    [TestMethod]
    public void NoMessages_NeverSurfacesAZeroedMessage()
    {
        // A payload-level failure (InvalidJson) leaves Count at 0; default(RpcMessage) would read as Success.
        RpcBufferPool pool = NewPool();
        EnvelopeState state = Rent(pool, "{"u8);
        state.Status = RpcParseStatus.InvalidJson;
        using RpcEnvelope envelope = state.CreateEnvelope();

        Assert.AreEqual(0, envelope.Count);
        Assert.ThrowsExactly<ArgumentOutOfRangeException>(() => _ = envelope[0]);
        Assert.ThrowsExactly<ArgumentOutOfRangeException>(() => _ = envelope.GetRef(0).Status);
        Assert.ThrowsExactly<ArgumentOutOfRangeException>(() => _ = envelope.GetMessageError(0));
    }

    [TestMethod]
    public void GetRef_PointsAtTheTableEntry()
    {
        RpcBufferPool pool = NewPool();
        EnvelopeState state = PopulateSingle(pool);
        state.AddMessage(Message(errorCode: 7, kind: RpcMessageKind.Notification));
        using RpcEnvelope envelope = state.CreateEnvelope();

        ref readonly RpcMessage second = ref envelope.GetRef(1);

        Assert.AreEqual(7, second.ErrorCode);
        Assert.AreEqual(RpcMessageKind.Notification, second.Kind);
        Assert.IsTrue(System.Runtime.CompilerServices.Unsafe.AreSame(
            ref System.Runtime.CompilerServices.Unsafe.AsRef(in second),
            ref state.GetMessageRef(1)));
    }

    [TestMethod]
    public void GetMessageError_ReturnsStatusAndRecordedOffset()
    {
        RpcBufferPool pool = NewPool();
        EnvelopeState state = Rent(pool, SinglePayload);
        state.AddMessage(Message());
        state.AddMessage(Message(status: RpcMessageStatus.InvalidId));
        state.AddMessage(Message(status: RpcMessageStatus.InvalidMethod));
        state.SetMessageErrorOffset(1, 23);
        using RpcEnvelope envelope = state.CreateEnvelope();

        Assert.AreEqual((RpcMessageStatus.Success, -1), envelope.GetMessageError(0), "gap before a recorded offset");
        Assert.AreEqual((RpcMessageStatus.InvalidId, 23), envelope.GetMessageError(1));
        Assert.AreEqual((RpcMessageStatus.InvalidMethod, -1), envelope.GetMessageError(2), "past the offset table");
    }

    [TestMethod]
    public void Slice_ResolvesPayloadAndArenaRanges()
    {
        RpcBufferPool pool = NewPool();
        EnvelopeState state = PopulateSingle(pool);
        Assert.AreEqual(RpcMessageStatus.Success, state.Arena.Append("unescaped"u8, out JsonRange arenaRange));
        using RpcEnvelope envelope = state.CreateEnvelope();

        Assert.AreEqual(SinglePayload.Length, arenaRange.Offset, "the arena starts right after the payload (§5.2)");
        Assert.IsTrue(envelope.Slice(RangeOf(SinglePayload, "latest")).SequenceEqual("latest"u8));
        Assert.IsTrue(envelope.Slice(new JsonRange(0, SinglePayload.Length)).SequenceEqual(SinglePayload));
        Assert.IsTrue(envelope.Slice(arenaRange).SequenceEqual("unescaped"u8));
        Assert.IsTrue(envelope.Slice(new JsonRange(arenaRange.Offset + 2, 3)).SequenceEqual("esc"u8));
        Assert.IsTrue(envelope.Slice(default).IsEmpty);
        Assert.IsTrue(envelope.Slice(new JsonRange(int.MaxValue, 0)).IsEmpty, "any empty range is empty");
    }

    [TestMethod]
    public void Slice_RejectsRangesOutsideTheAddressSpace()
    {
        RpcBufferPool pool = NewPool();
        EnvelopeState state = PopulateSingle(pool);
        Assert.AreEqual(RpcMessageStatus.Success, state.Arena.Append("abc"u8, out JsonRange arenaRange));
        using RpcEnvelope envelope = state.CreateEnvelope();
        int payloadLength = SinglePayload.Length;

        JsonRange[] rejected =
        [
            new(payloadLength - 1, 2),                    // crosses from payload into arena
            new(arenaRange.Offset, 4),                    // past the committed arena bytes
            new(arenaRange.End, 1),                       // reserved by the chunk, never committed
            new(arenaRange.Offset + RpcArena.FirstChunkBytes, 1), // past the only chunk
            new(int.MaxValue - 1, 1),
            new(0, int.MaxValue),
        ];

        foreach (JsonRange range in rejected)
        {
            Assert.ThrowsExactly<ArgumentOutOfRangeException>(() => _ = envelope.Slice(range).Length, $"({range.Offset}, {range.Length})");
            Assert.AreEqual(RpcWriteStatus.InvalidArgument, envelope.CopyTo(range, new ArrayBufferWriter<byte>()), $"({range.Offset}, {range.Length})");
        }
    }

    [TestMethod]
    public void CopyTo_AppendsTheBytes()
    {
        RpcBufferPool pool = NewPool();
        using RpcEnvelope envelope = CreateSingle(pool);
        ArrayBufferWriter<byte> writer = new();
        writer.Write("pre:"u8);

        RpcWriteStatus status = envelope.CopyTo(RangeOf(SinglePayload, "eth_call"), writer);

        Assert.AreEqual(RpcWriteStatus.Success, status);
        Assert.IsTrue(writer.WrittenSpan.SequenceEqual("pre:eth_call"u8));
    }

    [TestMethod]
    public void CopyTo_EmptyRange_WritesNothing()
    {
        using RpcEnvelope envelope = CreateSingle(NewPool());
        ArrayBufferWriter<byte> writer = new();

        Assert.AreEqual(RpcWriteStatus.Success, envelope.CopyTo(default, writer));
        Assert.AreEqual(0, writer.WrittenCount);
    }

    [TestMethod]
    public void CopyTo_PooledWriter_UsesTheBudgetedPath()
    {
        RpcBufferPool envelopePool = NewPool();
        using RpcEnvelope envelope = CreateSingle(envelopePool);
        RpcBufferPool writerPool = NewPool();
        using PooledBufferWriter writer = new(writerPool);

        Assert.AreEqual(RpcWriteStatus.Success, envelope.CopyTo(new JsonRange(0, SinglePayload.Length), writer));
        Assert.IsTrue(writer.WrittenSpan.SequenceEqual(SinglePayload));
    }

    [TestMethod]
    public void CopyTo_PooledWriterBudgetRefused_ReturnsResourceExhaustedAndWritesNothing()
    {
        using RpcEnvelope envelope = CreateSingle(NewPool());
        RpcBufferPool tightPool = NewPool(budget: 16);
        using PooledBufferWriter writer = new(tightPool);

        RpcWriteStatus status = envelope.CopyTo(new JsonRange(0, SinglePayload.Length), writer);

        Assert.AreEqual(RpcWriteStatus.ResourceExhausted, status);
        Assert.AreEqual(0, writer.WrittenCount);
        Assert.AreEqual(0, tightPool.OutstandingBytes);
    }

    [TestMethod]
    public void CopyTo_WriterReturningAShortSpan_ReturnsInvalidArgumentAndDoesNotAdvance()
    {
        using RpcEnvelope envelope = CreateSingle(NewPool());
        ShortSpanWriter writer = new(2);

        Assert.AreEqual(RpcWriteStatus.InvalidArgument, envelope.CopyTo(new JsonRange(0, 10), writer));
        Assert.AreEqual(0, writer.Advanced);
    }

    [TestMethod]
    public void CopyTo_WriterThatRecyclesTheState_ThrowsAndLeavesNoForeignBytes()
    {
        // GetSpan disposes the envelope and re-populates the same pooled state with another tenant's bytes (0x77).
        RpcBufferPool pool = NewPool(capacity: 1);
        RpcEnvelope envelope = CreateSingle(pool);
        RpcEnvelope other = default;
        byte[] foreign = new byte[SinglePayload.Length];
        foreign.AsSpan().Fill(0x77);
        ReentrantWriter writer = new(() =>
        {
            envelope.Dispose();
            other = Rent(pool, foreign).CreateEnvelope();
        });

        Assert.ThrowsExactly<ObjectDisposedException>(() => envelope.CopyTo(new JsonRange(0, SinglePayload.Length), writer));

        Assert.AreEqual(1, writer.GetSpanCalls);
        Assert.AreEqual(0, writer.Advanced);
        BufferAssert.All(writer.Buffer, 0, "no byte of the recycled payload may remain in the caller's buffer");
        Assert.IsTrue(other.IsValid, "the writer really did recycle the state");
        other.Dispose();
    }

    [TestMethod]
    public void CopyTo_WriterThatOnlyDisposes_ThrowsAndLeavesTheBufferClean()
    {
        RpcBufferPool pool = NewPool(capacity: 1);
        RpcEnvelope envelope = CreateSingle(pool);
        ReentrantWriter writer = new(() => envelope.Dispose());

        Assert.ThrowsExactly<ObjectDisposedException>(() => envelope.CopyTo(new JsonRange(0, 8), writer));
        BufferAssert.All(writer.Buffer, 0);
        Assert.AreEqual(0, pool.OutstandingBytes);
    }

    [TestMethod]
    public void CopyTo_WriterThatDisposesAndReturnsAShortSpan_ThrowsObjectDisposed()
    {
        RpcBufferPool pool = NewPool();
        RpcEnvelope envelope = CreateSingle(pool);
        ReentrantWriter writer = new(() => envelope.Dispose(), bufferLength: 2);

        Assert.ThrowsExactly<ObjectDisposedException>(() => envelope.CopyTo(new JsonRange(0, 8), writer), "disposal wins over the writer's short span");
        Assert.AreEqual(0, writer.Advanced);
    }

    [TestMethod]
    public void CopyTo_StaleHandle_NeverTouchesTheWriter()
    {
        RpcEnvelope envelope = CreateSingle(NewPool());
        envelope.Dispose();
        ReentrantWriter writer = new(() => { });

        Assert.ThrowsExactly<ObjectDisposedException>(() => envelope.CopyTo(new JsonRange(0, 8), writer));
        Assert.AreEqual(0, writer.GetSpanCalls, "a stale handle must not grow the writer or charge its budget");
    }

    [TestMethod]
    public void CopyTo_InvalidRange_NeverTouchesTheWriter()
    {
        using RpcEnvelope envelope = CreateSingle(NewPool());
        ReentrantWriter writer = new(() => { });

        Assert.AreEqual(RpcWriteStatus.InvalidArgument, envelope.CopyTo(new JsonRange(0, SinglePayload.Length + 1), writer));
        Assert.AreEqual(0, writer.GetSpanCalls);
    }

    [TestMethod]
    public void GetRef_AfterTheStateIsRecycled_ThrowsObjectDisposedNotOutOfRange()
    {
        // The recycled state has no messages, so an index lookup alone would report a bad index.
        RpcBufferPool pool = NewPool(capacity: 1);
        RpcEnvelope stale = CreateSingle(pool);
        stale.Dispose();
        using RpcEnvelope empty = Rent(pool, "{"u8).CreateEnvelope();

        Assert.ThrowsExactly<ObjectDisposedException>(() => _ = stale.GetRef(0).Kind);
        Assert.ThrowsExactly<ArgumentOutOfRangeException>(() => _ = empty.GetRef(0).Kind);
    }

    [TestMethod]
    public void CopyTo_NullDestination_Throws()
    {
        using RpcEnvelope envelope = CreateSingle(NewPool());

        Assert.ThrowsExactly<ArgumentNullException>(() => envelope.CopyTo(default, null!));
    }

    [TestMethod]
    public void Fields_AreSlicedPerMessage()
    {
        RpcBufferPool pool = NewPool();
        EnvelopeState state = PopulateSingle(pool);
        int secondStart = state.FieldCount;
        state.AddField(Field(BlockTagField, new JsonRange(1, 2), paramIndex: 0));
        state.AddMessage(Message(fieldStart: secondStart, fieldCount: 1));
        state.AddMessage(Message(fieldStart: state.FieldCount, fieldCount: 0));
        using RpcEnvelope envelope = state.CreateEnvelope();

        ReadOnlySpan<RpcField> first = envelope.GetFields(0);
        ReadOnlySpan<RpcField> second = envelope.GetFields(1);

        Assert.AreEqual(3, first.Length);
        Assert.AreEqual(CallObjectField, first[0].Id);
        Assert.AreEqual(1, second.Length);
        Assert.AreEqual(new JsonRange(1, 2), second[0].Range);
        Assert.IsTrue(envelope.GetFields(2).IsEmpty);
    }

    [TestMethod]
    public void TryGetField_FindsTheFirstMatchOrNothing()
    {
        RpcBufferPool pool = NewPool();
        EnvelopeState state = Rent(pool, SinglePayload);
        state.AddField(Field(ToField, new JsonRange(1, 1)));
        state.AddField(Field(ToField, new JsonRange(2, 1)));
        state.AddMessage(Message(fieldCount: 2));
        using RpcEnvelope envelope = state.CreateEnvelope();

        Assert.IsTrue(envelope.TryGetField(0, ToField, out RpcField field));
        Assert.AreEqual(new JsonRange(1, 1), field.Range);
        Assert.IsFalse(envelope.TryGetField(0, AbsentField, out RpcField missing));
        Assert.AreEqual(default(JsonRange), missing.Range);
        Assert.IsFalse(envelope.TryGetField(0, default, out _));
    }

    [TestMethod]
    public void TryGetParam_MatchesPositionsOnly()
    {
        RpcBufferPool pool = NewPool();
        EnvelopeState state = Rent(pool, SinglePayload);
        state.AddField(Field(ToField, new JsonRange(1, 1)));
        state.AddField(Field(BlockTagField, new JsonRange(2, 1), paramIndex: 1));
        state.AddMessage(Message(fieldCount: 2));
        using RpcEnvelope envelope = state.CreateEnvelope();

        Assert.IsTrue(envelope.TryGetParam(0, 1, out RpcField param));
        Assert.AreEqual(BlockTagField, param.Id);
        Assert.IsFalse(envelope.TryGetParam(0, 0, out _));
        Assert.IsFalse(envelope.TryGetParam(0, RpcField.NotPositional, out _), "255 marks a non-positional field, so it never matches");
        Assert.IsFalse(envelope.TryGetParam(0, int.MaxValue, out _));
        Assert.ThrowsExactly<ArgumentOutOfRangeException>(() => _ = envelope.TryGetParam(0, -1, out _));
    }

    [TestMethod]
    public void FieldSliceOutsideTheTable_ThrowsInvalidOperation()
    {
        // Only a walk bug can produce this; the envelope refuses to read past the field table.
        RpcBufferPool pool = NewPool();
        EnvelopeState state = Rent(pool, SinglePayload);
        state.AddField(Field(ToField, new JsonRange(1, 1)));
        state.AddMessage(Message(fieldStart: 1, fieldCount: 1));
        using RpcEnvelope envelope = state.CreateEnvelope();

        Assert.ThrowsExactly<InvalidOperationException>(() => _ = envelope.GetFields(0).Length);
        Assert.ThrowsExactly<InvalidOperationException>(() => _ = envelope.TryGetField(0, ToField, out _));
        Assert.ThrowsExactly<InvalidOperationException>(() => _ = envelope.TryGetParam(0, 0, out _));
    }

    [TestMethod]
    public void MethodAndId_ResolveFromPayloadOrArena()
    {
        RpcBufferPool pool = NewPool();
        EnvelopeState state = Rent(pool, SinglePayload);
        Assert.AreEqual(RpcMessageStatus.Success, state.Arena.Append("eth_call"u8, out JsonRange unescaped));
        state.AddMessage(Message(method: unescaped, id: RangeOf(SinglePayload, "42"), idKind: RpcIdKind.Integer));
        state.AddMessage(Message(kind: RpcMessageKind.Notification));
        using RpcEnvelope envelope = state.CreateEnvelope();

        Assert.IsTrue(envelope.GetMethodName(0).SequenceEqual("eth_call"u8));
        Assert.IsTrue(envelope.GetIdToken(0).SequenceEqual("42"u8));
        Assert.IsTrue(envelope.GetMethodName(1).IsEmpty);
        Assert.IsTrue(envelope.GetIdToken(1).IsEmpty, "no id exposed");
    }

    [TestMethod]
    [DataRow("42", RpcIdKind.Integer, true, 42L)]
    [DataRow("-7", RpcIdKind.Integer, true, -7L)]
    [DataRow("0", RpcIdKind.Integer, true, 0L)]
    [DataRow("9223372036854775807", RpcIdKind.Integer, true, long.MaxValue)]
    [DataRow("-9223372036854775808", RpcIdKind.Integer, true, long.MinValue)]
    [DataRow("9223372036854775808", RpcIdKind.Integer, false, 0L)]
    [DataRow("18446744073709551616", RpcIdKind.Integer, false, 0L)]
    [DataRow("12a", RpcIdKind.Integer, false, 0L)]
    [DataRow("1.5", RpcIdKind.Number, false, 0L)]
    [DataRow("1e3", RpcIdKind.Number, false, 0L)]
    [DataRow("\"5\"", RpcIdKind.String, false, 0L)]
    [DataRow("null", RpcIdKind.Null, false, 0L)]
    public void TryGetIdInt64_DecodesOnlyIntegerIdsThatFit(string token, RpcIdKind kind, bool expected, long expectedId)
    {
        byte[] payload = Encoding.UTF8.GetBytes($"{{\"id\":{token}}}");
        RpcBufferPool pool = NewPool();
        EnvelopeState state = Rent(pool, payload);
        state.AddMessage(Message(id: RangeOf(payload, token), idKind: kind));
        using RpcEnvelope envelope = state.CreateEnvelope();

        Assert.AreEqual(expected, envelope.TryGetIdInt64(0, out long id));
        Assert.AreEqual(expectedId, id);
    }

    [TestMethod]
    public void TryGetIdInt64_IntegerKindWithAnEmptyOrBadRange_FailsClosed()
    {
        RpcBufferPool pool = NewPool();
        EnvelopeState state = Rent(pool, SinglePayload);
        state.AddMessage(Message(idKind: RpcIdKind.Integer));
        state.AddMessage(Message(id: new JsonRange(SinglePayload.Length - 1, 5), idKind: RpcIdKind.Integer));
        using RpcEnvelope envelope = state.CreateEnvelope();

        Assert.IsFalse(envelope.TryGetIdInt64(0, out long empty));
        Assert.AreEqual(0, empty);
        Assert.IsFalse(envelope.TryGetIdInt64(1, out _));
    }

    [TestMethod]
    public void TablesBeyondInlineCapacity_ReadTheSameAsInline()
    {
        RpcBufferPool pool = NewPool();
        EnvelopeState state = Rent(pool, SinglePayload);
        const int Messages = 5;
        const int FieldsPerMessage = 30;
        for (int m = 0; m < Messages; m++)
        {
            int start = state.FieldCount;
            for (int f = 0; f < FieldsPerMessage; f++)
            {
                state.AddField(Field(new RpcFieldId(RpcProtocol.Evm, (byte)f), new JsonRange(m, f), paramIndex: (byte)f));
            }

            state.AddMessage(Message(fieldStart: start, fieldCount: FieldsPerMessage, errorCode: m));
            state.SetMessageErrorOffset(m, 100 + m);
        }

        Assert.IsGreaterThan(1, state.MessageCount, "the message table spilled");
        Assert.IsGreaterThan(EnvelopeState.InlineFieldCount, state.FieldCount, "the field table spilled");
        using RpcEnvelope envelope = state.CreateEnvelope();

        Assert.AreEqual(Messages, envelope.Count);
        for (int m = 0; m < Messages; m++)
        {
            Assert.AreEqual(m, envelope[m].ErrorCode);
            Assert.AreEqual(100 + m, envelope.GetMessageError(m).Offset);
            Assert.AreEqual(FieldsPerMessage, envelope.GetFields(m).Length);
            Assert.IsTrue(envelope.TryGetParam(m, 29, out RpcField last));
            Assert.AreEqual(new JsonRange(m, 29), last.Range);
        }
    }
}
