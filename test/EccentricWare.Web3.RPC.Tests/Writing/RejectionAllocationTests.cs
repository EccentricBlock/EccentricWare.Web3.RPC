using System.Buffers;
using EccentricWare.Web3.RPC.Buffers;
using EccentricWare.Web3.RPC.Parsing;
using EccentricWare.Web3.RPC.Tests.Parser;
using EccentricWare.Web3.RPC.Writing;

namespace EccentricWare.Web3.RPC.Tests.Writing;

/// <summary>
/// <see cref="RpcErrorWriter.TryWriteRejection"/> allocates nothing after warm-up (§5.7), on every path: a payload error
/// with and without an envelope, a rejected batch with every kind of entry, a failed single message, a non-rejection,
/// and a refused output. The class runs alone so other tests cannot disturb tier-up or pool warm-up.
/// </summary>
[TestClass]
[DoNotParallelize]
public sealed class RejectionAllocationTests
{
    private static readonly string[] Payloads =
    [
        """{"jsonrpc":"2.0","id":1,"method":"m",}""",
        "[]",
        "[" +
        """{"jsonrpc":"2.0","id":1,"method":"m"},{"jsonrpc":"2.0","method":"n"},{"jsonrpc":"2.0","id":"a","method":""},2,""" +
        "{\"jsonrpc\":\"2.0\",\"id\":4,\"method\":\"\\uD800\"},{\"jsonrpc\":\"2.0\",\"id\":5,\"method\":\"m\",\"params\":[{\"\\uD800\":1}]}]",
        """[{"jsonrpc":"2.0","id":1,"method":"m"},{"jsonrpc":"2.0","id":1,"method":"m"},{"jsonrpc":"2.0","id":2,"method":"m"}]""",
        """{"jsonrpc":"2.0","id":"x","params":[]}""",
        """{"jsonrpc":"2.0","id":1,"method":"m"}""",
    ];

    [TestMethod]
    [TestCategory(Allocations.Category)]
    public void Rejection_OnPooledOutput_AllocatesNothingAfterWarmUp()
    {
        RpcBufferPool pool = WriterAssert.BudgetPool(long.MaxValue);
        using PooledBufferWriter output = new(pool);
        Parsed[] parsed = ParseAll(TestProfiles.Strict);
        try
        {
            Verify(parsed, output, StrictRejected, RpcWriteStatus.Success);
            WriteAll(parsed, output, 100);

            long allocated = Allocations.OnThisThread(() => WriteAll(parsed, output, 10_000));

            Allocations.Check(() => Assert.AreEqual(0, allocated));
        }
        finally
        {
            DisposeAll(parsed);
        }
    }

    [TestMethod]
    [TestCategory(Allocations.Category)]
    public void Rejection_OnAForeignOutput_AllocatesNothingAfterWarmUp()
    {
        ArrayBufferWriter<byte> output = new(4096);
        Parsed[] parsed = ParseAll(TestProfiles.Compatible with { Profile = RpcProfile.Compatible with { AllowDuplicateBatchIds = false } });
        try
        {
            Verify(parsed, output, CompatibleRejected, RpcWriteStatus.Success);
            WriteAll(parsed, output, 100);

            long allocated = Allocations.OnThisThread(() => WriteAll(parsed, output, 10_000));

            Allocations.Check(() => Assert.AreEqual(0, allocated));
        }
        finally
        {
            DisposeAll(parsed);
        }
    }

    [TestMethod]
    [TestCategory(Allocations.Category)]
    public void RefusedOutput_AllocatesNothing()
    {
        RpcBufferPool refusing = WriterAssert.BudgetPool(16);
        using PooledBufferWriter output = new(refusing);
        Parsed[] parsed = ParseAll(TestProfiles.Strict);
        try
        {
            Verify(parsed, output, StrictRejected, RpcWriteStatus.ResourceExhausted);
            WriteAll(parsed, output, 100);

            long allocated = Allocations.OnThisThread(() => WriteAll(parsed, output, 10_000));

            Allocations.Check(() => Assert.AreEqual(0, allocated));
            Assert.AreEqual(0, refusing.OutstandingBytes);
        }
        finally
        {
            DisposeAll(parsed);
        }
    }

    // Which payloads each profile rejects; the default-envelope call that WriteAll adds is always a rejection.
    private static readonly bool[] StrictRejected = [true, true, true, true, true, false];

    private static readonly bool[] CompatibleRejected = [true, true, false, true, true, false];

    // Checks the outcome of every path the measurement runs, so an early exit cannot pass for zero allocations.
    private static void Verify(Parsed[] parsed, IBufferWriter<byte> output, bool[] expectRejected, RpcWriteStatus rejectedStatus)
    {
        for (int i = 0; i < parsed.Length; i++)
        {
            Reset(output);
            RpcWriteStatus status = RpcErrorWriter.TryWriteRejection(parsed[i].Envelope, parsed[i].Returned, RpcErrorMapping.Default, output, out bool rejected, out _);
            Assert.AreEqual(expectRejected[i] ? rejectedStatus : RpcWriteStatus.Success, status, $"payload {i}");
            Assert.AreEqual(expectRejected[i], rejected, $"payload {i}: a rejection, written or refused, is never \"forward\"");
        }

        Reset(output);
        Assert.AreEqual(rejectedStatus, RpcErrorWriter.TryWriteRejection(default, RpcParseStatus.PayloadTimeout, RpcErrorMapping.Default, output, out _, out _));
    }

    private static Parsed[] ParseAll(RpcParserOptions options)
    {
        RpcParser parser = ParserKit.Parser(options);
        return [.. Payloads.Select(p => ParserKit.Parse(parser, TestPayloads.Utf8(p)))];
    }

    private static void DisposeAll(Parsed[] parsed)
    {
        foreach (Parsed p in parsed)
        {
            p.Dispose();
        }
    }

    private static void WriteAll(Parsed[] parsed, IBufferWriter<byte> output, int iterations)
    {
        for (int n = 0; n < iterations; n++)
        {
            foreach (Parsed p in parsed)
            {
                Reset(output);
                RpcErrorWriter.TryWriteRejection(p.Envelope, p.Returned, RpcErrorMapping.Default, output, out _, out _);
            }

            // A default envelope after an ingest failure (§7.1).
            Reset(output);
            RpcErrorWriter.TryWriteRejection(default, RpcParseStatus.PayloadTimeout, RpcErrorMapping.Default, output, out _, out _);
        }
    }

    private static void Reset(IBufferWriter<byte> output)
    {
        if (output is PooledBufferWriter pooled)
        {
            pooled.Reset();
        }
        else
        {
            ((ArrayBufferWriter<byte>)output).ResetWrittenCount();
        }
    }

}
