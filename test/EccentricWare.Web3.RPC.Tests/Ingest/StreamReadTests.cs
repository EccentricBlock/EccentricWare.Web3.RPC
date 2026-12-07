using EccentricWare.Web3.RPC.Buffers;
using EccentricWare.Web3.RPC.Ingest;
using static EccentricWare.Web3.RPC.Tests.Ingest.IngestTestKit;

namespace EccentricWare.Web3.RPC.Tests.Ingest;

/// <summary>The progressive stream read (§5.6): statuses, boundaries, growth, hygiene and leaks.</summary>
[TestClass]
public sealed class StreamReadTests
{
    private const int Limit = 5000;

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public async Task Stream_ReadsTheBody_AndRunsTheParseStep(bool yieldEachRead)
    {
        RecordingArrayPool<byte> small = new(recordRents: true);
        RpcBufferPool pool = NewPool(small);
        StubParseStep step = new() { CapturePayload = true, ParseStatus = RpcParseStatus.InvalidJson };
        byte[] body = Body(1000);

        RpcParseResult result = await Complete(Read(new ScriptedStream(body, chunk: 300, yieldEachRead), null, NewOptions(pool), step));

        Assert.AreEqual(RpcParseStatus.InvalidJson, result.Status, "the parse step's status passes through");
        Assert.IsTrue(result.Envelope.IsValid, "ingest succeeded, so the envelope is valid whatever the parse status (§7.1)");
        Assert.AreEqual(RpcParseStatus.InvalidJson, result.Envelope.Status);
        Assert.AreEqual(1, step.ParseCount);
        Assert.AreEqual(0, step.FailureCount);
        CollectionAssert.AreEqual(body, step.LastPayload);
        CollectionAssert.AreEqual(body, PayloadOf(result.Envelope));
        Assert.AreEqual(RpcEnvelopeFlags.None, result.Envelope.Flags);
        Assert.AreEqual(Context.ExchangeId, result.Envelope.ExchangeId);

        result.Envelope.Dispose();
        small.AssertEveryArrayReturnedOnce();
        Assert.AreEqual(0, pool.OutstandingBytes);
    }

    [TestMethod]
    [DataRow(Limit - 1, false, RpcParseStatus.Success)]
    [DataRow(Limit - 1, true, RpcParseStatus.Success)]
    [DataRow(Limit, false, RpcParseStatus.Success, DisplayName = "ChainDall off-by-one: exactly the limit, no declared length")]
    [DataRow(Limit, true, RpcParseStatus.Success, DisplayName = "ChainDall off-by-one: exactly the limit, declared")]
    [DataRow(Limit + 1, false, RpcParseStatus.PayloadTooLarge)]
    public async Task Stream_Boundaries(int length, bool declared, RpcParseStatus expected)
    {
        foreach (int chunk in (int[])[1000, 4999, int.MaxValue])
        {
            RecordingArrayPool<byte> small = new(recordRents: true);
            RpcBufferPool pool = NewPool(small);
            StubParseStep step = new();
            ScriptedStream stream = new(Body(length), chunk);
            RpcIngestOptions ingest = RpcIngestOptions.Default with { InitialBufferBytes = 1024 };

            RpcParseResult result = await Complete(Read(stream, declared ? length : null, NewOptions(pool, Limit, ingest), step));

            Assert.AreEqual(expected, result.Status, $"chunk {chunk}");
            if (expected == RpcParseStatus.Success)
            {
                Assert.AreEqual(length, result.Envelope.PayloadLength);
                CollectionAssert.AreEqual(Body(length), PayloadOf(result.Envelope));
                result.Envelope.Dispose();
            }
            else
            {
                Assert.AreEqual(default, result.Envelope, "ingest failure gives a default envelope (§7.1)");
                Assert.IsFalse(result.IsPayloadSuccess);
                Assert.AreEqual(1, step.FailureCount);
                Assert.AreEqual(new RpcParseError(expected, Limit, -1), step.LastFailure);
            }

            Assert.IsLessThanOrEqualTo(Limit, small.Requested.Max(), "never rent more than the limit (F30)");
            small.AssertEveryArrayReturnedOnce();
            Assert.AreEqual(0, pool.OutstandingBytes);
        }
    }

    [TestMethod]
    public async Task Stream_DeclaredLengthOverTheLimit_IsRefusedBeforeAnyRead()
    {
        RecordingArrayPool<byte> small = new(recordRents: true);
        RpcBufferPool pool = NewPool(small, capacity: 1);
        StubParseStep step = new();
        ScriptedStream stream = new(Body(Limit + 1));

        ValueTask<RpcParseResult> read = Read(stream, Limit + 1, NewOptions(pool, Limit), step);

        Assert.IsTrue(read.IsCompletedSuccessfully);
        RpcParseResult result = await Complete(read);
        Assert.AreEqual(RpcParseStatus.PayloadTooLarge, result.Status);
        Assert.AreEqual(default, result.Envelope);
        Assert.AreEqual(0, stream.Reads);
        Assert.IsEmpty(small.Requested);
        Assert.AreEqual(0, pool.EnvelopeStates.Count, "no state was rented");
        Assert.AreEqual(1, step.FailureCount);
        Assert.AreEqual(Context, step.LastFailureContext);

        RpcParseResult huge = await Complete(Read(stream, long.MaxValue, NewOptions(pool, Limit), step));
        Assert.AreEqual(RpcParseStatus.PayloadTooLarge, huge.Status);
        Assert.AreEqual(0, stream.Reads);
    }

    [TestMethod]
    [DataRow(100, 101, RpcParseStatus.PayloadTooLong, 100)]
    [DataRow(100, 5000, RpcParseStatus.PayloadTooLong, 100)]
    [DataRow(0, 1, RpcParseStatus.PayloadTooLong, 0)]
    [DataRow(100, 99, RpcParseStatus.PayloadTruncated, 99)]
    [DataRow(100, 1, RpcParseStatus.PayloadTruncated, 1)]
    [DataRow(0, 0, RpcParseStatus.PayloadEmpty, 0)]
    [DataRow(100, 0, RpcParseStatus.PayloadEmpty, 0, DisplayName = "declared 100, nothing sent: PayloadEmpty outranks PayloadTruncated")]
    [DataRow(Limit, Limit + 1, RpcParseStatus.PayloadTooLarge, Limit, DisplayName = "declared at the limit, one byte more: PayloadTooLarge outranks PayloadTooLong")]
    [DataRow(Limit, Limit, RpcParseStatus.Success, Limit)]
    [DataRow(100, 100, RpcParseStatus.Success, 100)]
    public async Task Stream_DeclaredLength_Mismatches(int declared, int sent, RpcParseStatus expected, int accepted)
    {
        RecordingArrayPool<byte> small = new(recordRents: true);
        RpcBufferPool pool = NewPool(small);
        StubParseStep step = new();

        RpcParseResult result = await Complete(Read(new ScriptedStream(Body(sent), chunk: 64), declared, NewOptions(pool, Limit), step));

        Assert.AreEqual(expected, result.Status);
        if (expected == RpcParseStatus.Success)
        {
            Assert.AreEqual(accepted, result.Envelope.PayloadLength);
            result.Envelope.Dispose();
        }
        else
        {
            Assert.AreEqual(default, result.Envelope);
            Assert.AreEqual(new RpcParseError(expected, accepted, -1), step.LastFailure);
        }

        small.AssertEveryArrayReturnedOnce();
        Assert.AreEqual(0, pool.OutstandingBytes);
    }

    [TestMethod]
    public async Task Stream_NoDeclaredLength_EmptyBody_GivesPayloadEmpty()
    {
        RpcBufferPool pool = NewPool();

        RpcParseResult result = await Complete(Read(new ScriptedStream([]), null, NewOptions(pool), new StubParseStep()));

        Assert.AreEqual(RpcParseStatus.PayloadEmpty, result.Status);
        Assert.AreEqual(0, pool.OutstandingBytes);
    }

    [TestMethod]
    public async Task Growth_StartsAtTheInitialSize_AndDoublesAsBytesArrive()
    {
        RecordingArrayPool<byte> small = new(recordRents: true);
        RpcBufferPool pool = NewPool(small);
        ScriptedStream stream = new(Body(300_000), chunk: 10_000);

        RpcParseResult result = await Complete(Read(stream, null, NewOptions(pool, 1 << 20), new StubParseStep()));

        Assert.AreEqual(RpcParseStatus.Success, result.Status);
        Assert.AreEqual("16384,32768,65536,131072,262144,524288", small.RequestedText);
        Assert.HasCount(5, small.Returns, "each outgrown buffer is returned as growth proceeds");
        result.Envelope.Dispose();
        small.AssertEveryArrayReturnedOnce();
    }

    [TestMethod]
    public async Task Growth_ExactBufferFill_DoesNotGrowWithoutAnotherByte()
    {
        RecordingArrayPool<byte> small = new(recordRents: true);
        ScriptedStream stream = new(Body(16_384), chunk: 4096);

        RpcParseResult result = await Complete(Read(stream, null, NewOptions(NewPool(small)), new StubParseStep()));

        Assert.AreEqual(RpcParseStatus.Success, result.Status);
        Assert.AreEqual("16384", small.RequestedText, "the probe found no byte, so nothing grew");
        result.Envelope.Dispose();
    }

    [TestMethod]
    [DataRow(1_000, "1000")]
    [DataRow(65_536, "65536")]
    [DataRow(300_000, "65536,131072,262144,300000")]
    public async Task Growth_WithDeclaredLength_TrustsItOnlyUpToTheThreshold(int declared, string expectedRents)
    {
        RecordingArrayPool<byte> small = new(recordRents: true);
        ScriptedStream stream = new(Body(declared), chunk: 50_000);

        RpcParseResult result = await Complete(Read(stream, declared, NewOptions(NewPool(small), 1 << 20), new StubParseStep()));

        Assert.AreEqual(RpcParseStatus.Success, result.Status);
        Assert.AreEqual(expectedRents, small.RequestedText);
        result.Envelope.Dispose();
    }

    [TestMethod]
    public async Task Growth_FirstBuffer_IsTheMinimumOfInitialAndTrustThreshold()
    {
        RecordingArrayPool<byte> small = new(recordRents: true);
        RpcIngestOptions ingest = RpcIngestOptions.Default with { InitialBufferBytes = 100_000, TrustDeclaredLengthUpTo = 40_000 };

        RpcParseResult result = await Complete(Read(new ScriptedStream(Body(10)), null, NewOptions(NewPool(small), 1 << 20, ingest), new StubParseStep()));

        Assert.AreEqual(RpcParseStatus.Success, result.Status);
        Assert.AreEqual("40000", small.RequestedText);
        result.Envelope.Dispose();
    }

    [TestMethod]
    [DataRow(Limit, RpcParseStatus.Success)]
    [DataRow(Limit + 1, RpcParseStatus.PayloadTooLarge)]
    [DataRow(Limit * 3, RpcParseStatus.PayloadTooLarge)]
    public async Task Growth_IsCappedAtExactlyTheLimit(int length, RpcParseStatus expected)
    {
        RecordingArrayPool<byte> small = new(recordRents: true);
        RpcBufferPool pool = NewPool(small);
        ScriptedStream stream = new(Body(length), chunk: 700);
        RpcIngestOptions ingest = RpcIngestOptions.Default with { InitialBufferBytes = 1024 };

        RpcParseResult result = await Complete(Read(stream, null, NewOptions(pool, Limit, ingest), new StubParseStep()));

        Assert.AreEqual(expected, result.Status);
        Assert.AreEqual("1024,2048,4096,5000", small.RequestedText, "doubling stops at the limit, never limit + 1");
        result.Envelope.Dispose();
        small.AssertEveryArrayReturnedOnce();
        Assert.AreEqual(0, pool.OutstandingBytes);
    }

    [TestMethod]
    public async Task Growth_AtAFourMebibyteLimit_HoldsExactlyFourMebibytes()
    {
        // F30: renting limit + 1 would hand out an 8 MiB array. The budget counts array lengths, so it shows the size.
        const int FourMiB = 4 << 20;
        RpcBufferPool pool = NewPool();
        StubParseStep step = new();

        RpcParseResult atLimit = await Complete(Read(new ScriptedStream(Body(FourMiB), chunk: 1 << 20), null, NewOptions(pool, FourMiB), step));

        Assert.AreEqual(RpcParseStatus.Success, atLimit.Status);
        Assert.AreEqual(FourMiB, atLimit.Envelope.PayloadLength);
        Assert.AreEqual(FourMiB, pool.OutstandingBytes);
        atLimit.Envelope.Dispose();

        RpcParseResult declared = await Complete(Read(new ScriptedStream(Body(FourMiB), chunk: 1 << 20), FourMiB, NewOptions(pool, FourMiB), step));
        Assert.AreEqual(RpcParseStatus.Success, declared.Status);
        Assert.AreEqual(FourMiB, pool.OutstandingBytes);
        declared.Envelope.Dispose();

        RpcParseResult over = await Complete(Read(new ScriptedStream(Body(FourMiB + 1), chunk: 1 << 20), null, NewOptions(pool, FourMiB), step));
        Assert.AreEqual(RpcParseStatus.PayloadTooLarge, over.Status);
        Assert.AreEqual(0, pool.OutstandingBytes);
    }

    [TestMethod]
    public async Task Hygiene_IntermediateBuffers_ArePoisonedOnReturn()
    {
        RecordingArrayPool<byte> small = new(recordRents: true);
        RpcBufferPool pool = NewPool(small, poison: true);

        RpcParseResult result = await Complete(Read(new ScriptedStream(Body(100_000), chunk: 9000), null, NewOptions(pool), new StubParseStep()));

        Assert.AreEqual(RpcParseStatus.Success, result.Status);
        IReadOnlyList<(byte[] Array, byte[] Snapshot)> intermediate = small.Returns;
        Assert.HasCount(3, intermediate, "16 KiB, 32 KiB and 64 KiB were outgrown");
        foreach ((byte[] _, byte[] snapshot) in intermediate)
        {
            Assert.IsTrue(snapshot.All(b => b == RpcBufferPool.PoisonByte), "an outgrown buffer is poisoned before it goes back");
        }

        result.Envelope.Dispose();
        Assert.IsTrue(small.Returns[^1].Snapshot.All(b => b == RpcBufferPool.PoisonByte), "the final buffer is poisoned on dispose");
        small.AssertEveryArrayReturnedOnce();
    }

    [TestMethod]
    public async Task Hygiene_IntermediateBuffers_AreClearedOnReturn()
    {
        const byte Fresh = 0xAA;
        RecordingArrayPool<byte> small = new(fill: Fresh, recordRents: true);
        RpcBufferPool pool = NewPool(small, poison: false);

        RpcParseResult result = await Complete(Read(new ScriptedStream(Body(40_000), chunk: 9000), null, NewOptions(pool), new StubParseStep()));

        Assert.AreEqual(RpcParseStatus.Success, result.Status);
        Assert.HasCount(2, small.Returns);
        foreach ((byte[] array, byte[] snapshot) in small.Returns)
        {
            Assert.IsTrue(snapshot.All(b => b == 0), $"the whole {array.Length}-byte buffer was filled and handed out, so all of it is cleared");
        }

        result.Envelope.Dispose();
    }

    [TestMethod]
    public async Task Hygiene_BytesTheStreamWroteBeyondItsCount_AreClearedOnDispose()
    {
        // A stream may write anywhere in the slice it is given, whatever count it reports. Disposal clears the slice.
        const byte Fresh = 0xAA;
        RecordingArrayPool<byte> small = new(fill: Fresh, recordRents: true);
        RpcBufferPool pool = NewPool(small, poison: false);
        ScriptedStream stream = new(Body(100), chunk: 10) { Scribble = 0x5C };

        RpcParseResult result = await Complete(Read(stream, null, NewOptions(pool), new StubParseStep()));

        Assert.AreEqual(RpcParseStatus.Success, result.Status);
        Assert.AreEqual(100, result.Envelope.PayloadLength);
        byte[] buffer = small.Rented.Single();
        Assert.AreEqual(0x5C, buffer[16_383], "the stream scribbled past the payload");
        result.Envelope.Dispose();
        Assert.IsTrue(small.SnapshotOf(buffer).All(b => b == 0), "everything handed to the stream is cleared, not only the payload");
    }

    [TestMethod]
    public async Task Hygiene_ProbeByte_IsClearedAfterUse()
    {
        RpcBufferPool pool = NewPool(capacity: 1);
        ScriptedStream stream = new(Body(Limit + 1));

        RpcParseResult result = await Complete(Read(stream, null, NewOptions(pool, Limit), new StubParseStep()));

        // The last read is the one-byte probe, which belongs to the pooled state (§5.6).
        Assert.AreEqual(RpcParseStatus.PayloadTooLarge, result.Status);
        Assert.AreEqual(1, stream.LastBuffer.Length, "the last read was the probe");
        Assert.AreEqual(0, stream.LastBuffer.Span[0], "the byte past the limit does not linger in the pooled state");
        Assert.IsTrue(pool.EnvelopeStates.TryRent(out _), "the failed read returned its state to the pool");
    }

    [TestMethod]
    public async Task Budget_RefusalOfTheFirstBuffer_GivesResourceExhausted_WithNoRead()
    {
        RpcBufferPool pool = NewPool(budget: 8192, capacity: 1);
        ScriptedStream stream = new(Body(100));
        StubParseStep step = new();

        RpcParseResult result = await Complete(Read(stream, null, NewOptions(pool), step));

        Assert.AreEqual(RpcParseStatus.ResourceExhausted, result.Status);
        Assert.AreEqual(default, result.Envelope);
        Assert.AreEqual(0, stream.Reads);
        Assert.AreEqual(1, step.FailureCount);
        Assert.AreEqual(0, pool.OutstandingBytes);
        Assert.AreEqual(1, pool.EnvelopeStates.Count, "the state went back to the pool");
    }

    [TestMethod]
    public async Task Budget_RefusalDuringGrowth_GivesResourceExhausted_AndReturnsTheBuffer()
    {
        // 16 KiB fits; growing needs 16 + 32 KiB live at once, which the budget refuses.
        RecordingArrayPool<byte> small = new(recordRents: true);
        RpcBufferPool pool = NewPool(small, budget: 40_000);

        RpcParseResult result = await Complete(Read(new ScriptedStream(Body(20_000), chunk: 4096), null, NewOptions(pool), new StubParseStep()));

        Assert.AreEqual(RpcParseStatus.ResourceExhausted, result.Status);
        Assert.AreEqual(default, result.Envelope);
        small.AssertEveryArrayReturnedOnce();
        Assert.AreEqual(0, pool.OutstandingBytes);
    }

    [TestMethod]
    public async Task StreamReportingMoreThanAsked_ThrowsToTheCaller_AndLeaksNothing()
    {
        RecordingArrayPool<byte> small = new(recordRents: true);
        RpcBufferPool pool = NewPool(small, capacity: 1);
        ScriptedStream stream = new(Body(100)) { OverReport = 1_000_000 };

        await Assert.ThrowsExactlyAsync<InvalidOperationException>(async () => await Complete(Read(stream, null, NewOptions(pool), new StubParseStep())));

        small.AssertEveryArrayReturnedOnce();
        Assert.AreEqual(0, pool.OutstandingBytes);
        Assert.AreEqual(1, pool.EnvelopeStates.Count);
    }

    [TestMethod]
    public void ArgumentErrors_ThrowSynchronously()
    {
        RpcOptions options = NewOptions(NewPool());
        StubParseStep step = new();
        ScriptedStream stream = new(Body(1));

        Assert.ThrowsExactly<ArgumentNullException>(() => Discard(Read(null!, null, options, step)));
        Assert.ThrowsExactly<ArgumentNullException>(() => Discard(Read(stream, null, null!, step)));
        Assert.ThrowsExactly<ArgumentNullException>(() => Discard(Read(stream, null, options, null!)));
        Assert.ThrowsExactly<ArgumentOutOfRangeException>(() => Discard(Read(stream, -1, options, step)));
        Assert.ThrowsExactly<ArgumentOutOfRangeException>(() => Discard(RpcPayloadReader.ReadAsync(stream, null, options, default, Context, step, default)));
        Assert.AreEqual(0, stream.Reads);
    }

    private static void Discard(ValueTask<RpcParseResult> read) => _ = read;
}
