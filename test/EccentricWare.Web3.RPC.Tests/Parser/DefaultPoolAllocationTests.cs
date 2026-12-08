using EccentricWare.Web3.RPC.Buffers;
using EccentricWare.Web3.RPC.Parsing;

namespace EccentricWare.Web3.RPC.Tests.Parser;

/// <summary>
/// §5.7 on the DEFAULT pool (<c>new RpcBufferPool()</c>): as many large payloads as the state pool holds, all live at
/// once, then released, round after round. The default small pool keeps at least one buffer per pooled state in every
/// size class, so once the first round has reached that peak every later round allocates nothing. (Review
/// reproduction: 64 payloads of 100 KiB used to re-allocate 4 MiB per round, because the 128 KiB class kept only 32.)
/// The class runs alone.
/// </summary>
[TestClass]
[DoNotParallelize]
public sealed class DefaultPoolAllocationTests
{
    [TestMethod]
    [TestCategory(Allocations.Category)]
    [DataRow(100_000, 128 * 1024)]
    [DataRow(300_000, 512 * 1024)]
    [DataRow(600_000, 1024 * 1024)]
    public void LargePayloadsHeldAtStateCapacity_OnTheDefaultPool_AllocateNothingAfterWarmUp(int payloadBytes, int sizeClass)
    {
        RpcBufferPool pool = new();
        int capacity = pool.EnvelopeStateCapacity;
        RpcParser parser = ParserKit.Parser(pool: pool);
        byte[] body = RawTransaction(payloadBytes);
        Assert.AreEqual(sizeClass, (int)System.Numerics.BitOperations.RoundUpToPowerOf2((uint)body.Length), "the payload lands in the intended class");
        RpcEnvelope[] live = new RpcEnvelope[capacity];

        void Round()
        {
            RpcParseContext context = ParserKit.Context;
            for (int i = 0; i < live.Length; i++)
            {
                parser.TryParseRequest(body, in context, out live[i], out _);
                if (!live[i].IsValid)
                {
                    throw new InvalidOperationException("parse failed");
                }
            }

            for (int i = 0; i < live.Length; i++)
            {
                live[i].Dispose();
            }
        }

        Round();
        Round();
        long allocated = Allocations.OnThisThread(() =>
        {
            Round();
            Round();
        });

        Allocations.Check(() => Assert.AreEqual(0, allocated, $"{capacity} live {sizeClass / 1024} KiB payloads per round"));
        Assert.AreEqual(0, pool.OutstandingBytes);
    }

    // An eth_sendRawTransaction request of exactly `length` bytes.
    private static byte[] RawTransaction(int length)
    {
        const string Prefix = "{\"jsonrpc\":\"2.0\",\"id\":1,\"method\":\"eth_sendRawTransaction\",\"params\":[\"0x";
        const string Suffix = "\"]}";
        return TestPayloads.Utf8(Prefix + new string('a', length - Prefix.Length - Suffix.Length) + Suffix);
    }
}
