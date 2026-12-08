using System.Buffers;
using EccentricWare.Web3.RPC.Buffers;
using EccentricWare.Web3.RPC.Parsing;
using EccentricWare.Web3.RPC.Writing;

namespace EccentricWare.Web3.RPC.Tests.Parser;

/// <summary>
/// §5.7 at concurrency above 1 for the synchronous paths: the span, sequence (single and multi-segment) and borrowed
/// entry points, and the writers on a pooled output, with every thread contending for one <see cref="RpcBufferPool"/>
/// (its default small pool, the state pool and the table budget). Measured by <see cref="ParallelSyncRounds"/> after a
/// priming round that holds one envelope per thread at once and a byte-pool prefill; every measured round must be 0 B.
/// The class runs alone.
/// </summary>
[TestClass]
[DoNotParallelize]
public sealed class ParallelSyncAllocationTests
{
    private const int ProcessorCountMarker = -1;
    private const int MeasuredRounds = 8;
    private static readonly TimeSpan RoundTimeout = TimeSpan.FromSeconds(120);

    public enum Payload
    {
        /// <summary>An <c>eth_call</c> request.</summary>
        Call,

        /// <summary>A batch of 100 <c>eth_getBalance</c> requests: spilled tables kept by the pooled states.</summary>
        BatchOf100,
    }

    [TestMethod]
    [TestCategory(Allocations.Category)]
    [DataRow(2, Entry.Span, Payload.Call)]
    [DataRow(ProcessorCountMarker, Entry.Span, Payload.Call)]
    [DataRow(ProcessorCountMarker, Entry.Span, Payload.BatchOf100)]
    [DataRow(ProcessorCountMarker, Entry.Sequence, Payload.Call)]
    [DataRow(ProcessorCountMarker, Entry.MultiSegmentSequence, Payload.Call)]
    [DataRow(ProcessorCountMarker, Entry.MultiSegmentSequence, Payload.BatchOf100)]
    [DataRow(ProcessorCountMarker, Entry.Borrowed, Payload.Call)]
    [DataRow(ProcessorCountMarker, Entry.Borrowed, Payload.BatchOf100)]
    public void ParseInParallel_AllocatesNothingAfterWarmUp(int threads, Entry entry, Payload payload)
    {
        threads = threads == ProcessorCountMarker ? Environment.ProcessorCount : threads;
        RpcBufferPool pool = new(poisonReturnedBuffers: false);
        Assert.IsGreaterThanOrEqualTo(threads, pool.EnvelopeStateCapacity, "§20 DR3: live envelopes stay within the state pool");
        RpcParser parser = ParserKit.Parser(TestProfiles.Strict, pool);
        byte[] body = payload == Payload.Call
            ? TestPayloads.Utf8("""{"jsonrpc":"2.0","id":1,"method":"eth_call","params":[{"from":"0x0000000000000000000000000000000000000002","to":"0x0000000000000000000000000000000000000001","data":"0x70a08231"},"latest"]}""")
            : TestPayloads.Utf8(ParserKit.Batch(100, i => $$"""{"jsonrpc":"2.0","id":{{i}},"method":"eth_getBalance","params":["0x0000000000000000000000000000000000000001","latest"]}"""));
        int expected = payload == Payload.Call ? 1 : 100;
        ReadOnlySequence<byte>[] segmented = new ReadOnlySequence<byte>[threads];
        for (int i = 0; i < threads; i++)
        {
            segmented[i] = Sequences.Segmented(body, 3);
        }

        RpcEnvelope[] held = new RpcEnvelope[threads];
        long[] parses = new long[threads];
        RpcEnvelope ParseOne(int i)
        {
            RpcParseContext context = ParserKit.Context;
            RpcEnvelope envelope;
            _ = entry switch
            {
                Entry.Span => parser.TryParseRequest(body, in context, out envelope, out _),
                Entry.Sequence => parser.TryParseRequest(new ReadOnlySequence<byte>(body), in context, out envelope, out _),
                Entry.MultiSegmentSequence => parser.TryParseRequest(segmented[i], in context, out envelope, out _),
                _ => parser.TryParseRequestBorrowed(body, in context, out envelope, out _),
            };
            if (!envelope.IsValid || envelope.Count != expected || envelope.Status != RpcParseStatus.Success)
            {
                throw new InvalidOperationException($"Unexpected parse: {envelope.IsValid}.");
            }

            parses[i]++;
            return envelope;
        }

        TestPools.Prefill(pool, 2 * threads, 16 * 1024);
        IReadOnlyList<long> rounds;
        using (ParallelSyncRounds run = new(threads, payload == Payload.Call ? 500 : 20, i => ParseOne(i).Dispose(), RoundTimeout))
        {
            run.Prime(i => held[i] = ParseOne(i), i => held[i].Dispose());
            rounds = run.Run(warmUp: 3, measured: MeasuredRounds);
        }

        Allocations.Check(() => Assert.IsTrue(rounds.All(bytes => bytes == 0), $"{threads} threads, {entry}, {payload}; rounds: {string.Join(", ", rounds)}"));
        Assert.AreEqual(0, pool.OutstandingBytes);
        Assert.AreEqual(0, pool.DuplicateStateReleases);
        Assert.AreEqual(0, pool.EnvelopeStates.CorruptSlots);
        Assert.IsTrue(parses.All(p => p > 0), "every thread parsed");
    }

    [TestMethod]
    [TestCategory(Allocations.Category)]
    [DataRow(2)]
    [DataRow(ProcessorCountMarker)]
    public void WritersInParallel_AllocateNothingAfterWarmUp(int threads)
    {
        threads = threads == ProcessorCountMarker ? Environment.ProcessorCount : threads;
        RpcBufferPool pool = new(poisonReturnedBuffers: false);
        PooledBufferWriter[] outputs = new PooledBufferWriter[threads];
        for (int i = 0; i < threads; i++)
        {
            outputs[i] = new PooledBufferWriter(pool);
        }

        void WriteOne(int i)
        {
            PooledBufferWriter output = outputs[i];
            output.Reset();
            RpcErrorWriter single = new(output);
            Expect(single.TryWriteError("\"id-1\""u8, RpcErrorMapping.GetCode(RpcParseStatus.InvalidJson), RpcErrorMapping.Default.GetMessageUtf8(RpcParseStatus.InvalidJson)));
            output.Reset();
            RpcBatchWriter batch = new(output, isBatch: true);
            Expect(batch.TryWriteError("1"u8, (int)RpcErrorCode.InvalidRequest, RpcErrorMapping.BatchRejectedMessageUtf8));
            Expect(batch.TryWriteError("\"a\""u8, RpcErrorMapping.GetCode(RpcMessageStatus.InvalidMethod, inMemberName: false), RpcErrorMapping.Default.GetMessageUtf8(RpcMessageStatus.InvalidMethod, inMemberName: false)));
            Expect(batch.TryComplete(out bool hasBody));
            if (!hasBody)
            {
                throw new InvalidOperationException("Expected a body.");
            }
        }

        IReadOnlyList<long> rounds;
        try
        {
            using ParallelSyncRounds run = new(threads, 2_000, WriteOne, RoundTimeout);
            rounds = run.Run(warmUp: 3, measured: MeasuredRounds);
        }
        finally
        {
            foreach (PooledBufferWriter output in outputs)
            {
                output.Dispose();
            }
        }

        Allocations.Check(() => Assert.IsTrue(rounds.All(bytes => bytes == 0), $"{threads} threads; rounds: {string.Join(", ", rounds)}"));
        Assert.AreEqual(0, pool.OutstandingBytes);
    }

    private static void Expect(RpcWriteStatus status)
    {
        if (status != RpcWriteStatus.Success)
        {
            throw new InvalidOperationException($"Unexpected {status}.");
        }
    }
}
