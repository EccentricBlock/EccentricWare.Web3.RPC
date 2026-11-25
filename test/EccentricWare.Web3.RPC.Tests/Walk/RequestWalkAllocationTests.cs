using System.Runtime.ExceptionServices;
using EccentricWare.Web3.RPC.Buffers;
using EccentricWare.Web3.RPC.Parsing;
using EccentricWare.Web3.RPC.Tests.Envelope;

namespace EccentricWare.Web3.RPC.Tests.Walk;

/// <summary>
/// G5 and §5.7: after warm-up the walk allocates nothing for any vector, valid or failing, and raises no exception,
/// first-chance included (R1 option B has no exception path). The class runs alone so the per-thread counters see only
/// this work.
/// </summary>
[TestClass]
[DoNotParallelize]
public sealed class RequestWalkAllocationTests
{
    [ThreadStatic]
    private static int _exceptionsOnThisThread;

    [TestMethod]
    public void EveryVector_AllocatesNothingAfterWarmUp()
    {
        RpcBufferPool pool = EnvelopeTestKit.NewPool(capacity: 4);
        IReadOnlyList<WalkVector> vectors = WalkVectors.All;
        for (int pass = 0; pass < 3; pass++)
        {
            foreach (WalkVector vector in vectors)
            {
                WalkOnce(pool, vector, borrowed: false);
                WalkOnce(pool, vector, borrowed: true);
            }
        }

        var failures = new List<string>();
        foreach (WalkVector vector in vectors)
        {
            long before = GC.GetAllocatedBytesForCurrentThread();
            for (int i = 0; i < 4; i++)
            {
                WalkOnce(pool, vector, borrowed: (i & 1) == 0);
            }

            long allocated = GC.GetAllocatedBytesForCurrentThread() - before;
            if (allocated != 0)
            {
                failures.Add($"{vector.Name}: {allocated} B");
            }
        }

        Assert.IsEmpty(failures, string.Join("; ", failures));
        Assert.AreEqual(0, pool.OutstandingBytes);
    }

    [TestMethod]
    public void EveryVector_RaisesNoFirstChanceException()
    {
        RpcBufferPool pool = EnvelopeTestKit.NewPool();
        _exceptionsOnThisThread = 0;
        AppDomain.CurrentDomain.FirstChanceException += Count;
        try
        {
            foreach (WalkVector vector in WalkVectors.All)
            {
                WalkOnce(pool, vector, borrowed: false);
                WalkOnce(pool, vector, borrowed: true);
            }

            foreach (byte[] mutation in RequestWalkFuzzTests.Mutations(seed: 7, count: 5_000))
            {
                WalkOnce(pool, new WalkVector("mutation", mutation, WalkKit.Compatible), borrowed: true);
            }
        }
        finally
        {
            AppDomain.CurrentDomain.FirstChanceException -= Count;
        }

        Assert.AreEqual(0, _exceptionsOnThisThread);
    }

    // Mirrors the parser: rent, attach, walk, publish, dispose. No test-side allocation on this path.
    private static void WalkOnce(RpcBufferPool pool, WalkVector vector, bool borrowed)
    {
        EnvelopeState state = WalkKit.Attach(pool, vector.Payload, vector.Options, borrowed);
        RpcRequestWalk.Walk(state, vector.Options, WalkKit.Registry, out _);
        RpcEnvelope envelope = state.CreateEnvelope();
        envelope.Dispose();
    }

    private static void Count(object? sender, FirstChanceExceptionEventArgs e) => _exceptionsOnThisThread++;
}
