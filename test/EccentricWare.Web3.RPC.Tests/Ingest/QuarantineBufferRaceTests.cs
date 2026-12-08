using EccentricWare.Web3.RPC.Buffers;
using EccentricWare.Web3.RPC.Ingest;
using EccentricWare.Web3.RPC.Parsing;
using static EccentricWare.Web3.RPC.Tests.Ingest.IngestTestKit;

namespace EccentricWare.Web3.RPC.Tests.Ingest;

/// <summary>
/// A quarantined read's buffer (§5.6, §20 DR19) can be handed back by two parties: the read's late completion and the
/// state's finaliser (<c>ReleaseAbandonedBuffer</c>). Only one may return it: a second return would let two tenants
/// share the array and refund its budget twice. The class runs alone.
/// </summary>
[TestClass]
[DoNotParallelize]
public sealed class QuarantineBufferRaceTests
{
    private static readonly RpcIngestOptions DurationOnly = RpcIngestOptions.Default with { MinDataRateBytesPerSecond = 0 };

    [TestMethod]
    public void LateCompletionRacingTheFinaliserRelease_ReturnsTheBufferOnce()
    {
        for (int round = 0; round < 300; round++)
        {
            FakeTimeProvider time = new();
            RpcBufferPool pool = NewPool(capacity: 2, poison: false);
            RpcOptions options = NewOptions(pool, ingest: DurationOnly, time: time);
            EnvelopeState state = EnvelopeState.Rent(pool, RpcDirection.ClientToServer, Context, 1 << 20);
            StreamReadOperation operation = new(state);
            state.StreamRead = operation;

            // The deadline fires as the second read is issued and the stream ignores it: the read completes with
            // PayloadTimeout and its buffer stays quarantined, rented and charged, until the stream lets go.
            ScriptedStream deaf = new(Body(10)) { StallAt = 1, IgnoreCancellation = true, CompleteStallInline = true };
            deaf.BeforeRead = i =>
            {
                if (i == 1)
                {
                    time.Advance(TimeSpan.FromSeconds(30));
                }
            };
            RpcParseContext context = Context;
#pragma warning disable CA2012 // Completes synchronously, as asserted; taking the result releases the caller's hold.
            ValueTask<RpcParseResult> read = operation.Start(deaf, null, 4 << 20, options.Ingest, time, in context, new StubParseStep(), CancellationToken.None);
            Assert.IsTrue(read.IsCompleted);
            Assert.AreEqual(RpcParseStatus.PayloadTimeout, read.Result.Status);
#pragma warning restore CA2012
            long quarantined = pool.OutstandingBytes;
            Assert.IsGreaterThan(0L, quarantined, "quarantined");

            // The late completion (inline in SetResult) and a finaliser's release, started together.
            using Barrier both = new(2);
            Task finaliser = Task.Run(() =>
            {
                both.SignalAndWait();
                operation.ReleaseAbandonedBuffer();
            });
            both.SignalAndWait();
            deaf.Held!.SetResult(0);
            Assert.IsTrue(finaliser.Wait(HangTimeout));

            Assert.AreEqual(0, pool.OutstandingBytes, $"round {round}: the buffer was refunded exactly once");
            Assert.IsTrue(pool.TryRent((int)quarantined, out byte[]? first));
            Assert.IsTrue(pool.TryRent((int)quarantined, out byte[]? second));
            Assert.AreNotSame(first, second, $"round {round}: the buffer is in the pool once, not twice");
            pool.Return(first, 0);
            pool.Return(second, 0);
        }
    }
}
