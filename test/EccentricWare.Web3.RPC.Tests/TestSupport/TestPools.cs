using System.Buffers;
using EccentricWare.Web3.RPC.Buffers;

namespace EccentricWare.Web3.RPC.Tests.TestSupport;

/// <summary>Buffer pools for tests. Imported statically into every test file by the project.</summary>
internal static class TestPools
{
    public static RpcBufferPool NewPool(ArrayPool<byte>? smallPool = null, long budget = long.MaxValue, int capacity = 8, bool poison = true) =>
        new(poisonReturnedBuffers: poison, smallPool: smallPool, maxOutstandingBytes: budget, envelopeStateCapacity: capacity);
}
