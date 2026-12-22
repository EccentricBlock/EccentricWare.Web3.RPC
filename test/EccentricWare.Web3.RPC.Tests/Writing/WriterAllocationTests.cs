using System.Buffers;
using EccentricWare.Web3.RPC.Buffers;
using EccentricWare.Web3.RPC.Writing;

namespace EccentricWare.Web3.RPC.Tests.Writing;

/// <summary>
/// Steady-state allocation checks for the writers and the mapping (§5.7). Each test warms up, then measures the current
/// thread. The class runs alone so other tests cannot disturb tier-up or pool warm-up.
/// </summary>
[TestClass]
[DoNotParallelize]
public sealed class WriterAllocationTests
{
    private static readonly RpcErrorMapping Custom = RpcErrorMapping.Default.WithMessages(
        [KeyValuePair.Create(RpcParseStatus.InvalidJson, "bad \"json\"\n")],
        [KeyValuePair.Create(RpcMessageStatus.InvalidEscape, "bad escape")]);

    [TestMethod]
    [TestCategory(Allocations.Category)]
    public void ErrorWriter_OnPooledOutput_AllocatesNothingAfterWarmUp()
    {
        RpcBufferPool pool = WriterAssert.BudgetPool(long.MaxValue);
        using PooledBufferWriter output = new(pool);
        WriteErrors(output, 100);

        long allocated = Allocations.OnThisThread(() => WriteErrors(output, 10_000));

        Allocations.Check(() => Assert.AreEqual(0, allocated));
    }

    [TestMethod]
    [TestCategory(Allocations.Category)]
    public void BatchWriter_OnPooledOutput_AllocatesNothingAfterWarmUp()
    {
        RpcBufferPool pool = WriterAssert.BudgetPool(long.MaxValue);
        using PooledBufferWriter output = new(pool);
        WriteBatches(output, 100);

        long allocated = Allocations.OnThisThread(() => WriteBatches(output, 10_000));

        Allocations.Check(() => Assert.AreEqual(0, allocated));
    }

    [TestMethod]
    [TestCategory(Allocations.Category)]
    public void Writers_OnAForeignOutput_AllocateNothingAfterWarmUp()
    {
        ArrayBufferWriter<byte> output = new(4096);
        WriteForeign(output, 100);

        long allocated = Allocations.OnThisThread(() => WriteForeign(output, 10_000));

        Allocations.Check(() => Assert.AreEqual(0, allocated));
    }

    [TestMethod]
    [TestCategory(Allocations.Category)]
    public void FailurePaths_AllocateNothing()
    {
        RpcBufferPool refusing = WriterAssert.BudgetPool(100);
        using PooledBufferWriter output = new(refusing);
        Fail(output, 100);

        long allocated = Allocations.OnThisThread(() => Fail(output, 10_000));

        Allocations.Check(() => Assert.AreEqual(0, allocated));
        Assert.AreEqual(0, refusing.OutstandingBytes);
    }

    [TestMethod]
    [TestCategory(Allocations.Category)]
    public void MappingLookups_AllocateNothing()
    {
        Lookups(10);

        long allocated = Allocations.OnThisThread(() => Lookups(10_000));

        Allocations.Check(() => Assert.AreEqual(0, allocated));
    }


    private static void WriteErrors(PooledBufferWriter output, int iterations)
    {
        for (int i = 0; i < iterations; i++)
        {
            output.Reset();
            RpcErrorWriter writer = new(output);
            Check(writer.TryWriteError("\"id-1\""u8, RpcErrorMapping.GetCode(RpcParseStatus.InvalidJson), Custom.GetMessageUtf8(RpcParseStatus.InvalidJson)));
            Expect(RpcWriteStatus.InvalidState, writer.TryWriteError([], -32600, "m"u8));
        }
    }

    private static void WriteBatches(PooledBufferWriter output, int iterations)
    {
        for (int i = 0; i < iterations; i++)
        {
            output.Reset();
            RpcBatchWriter writer = new(output, isBatch: true);
            Check(writer.TryWriteError("1"u8, (int)RpcErrorCode.InvalidRequest, RpcErrorMapping.BatchRejectedMessageUtf8));
            Check(writer.TryWriteError("\"a\""u8, RpcErrorMapping.GetCode(RpcMessageStatus.InvalidMethod, inMemberName: false), RpcErrorMapping.Default.GetMessageUtf8(RpcMessageStatus.InvalidMethod, inMemberName: false)));
            Check(writer.TryWriteError([], RpcErrorMapping.GetCode(RpcMessageStatus.NotAnObject, inMemberName: false), RpcErrorMapping.Default.GetMessageUtf8(RpcMessageStatus.NotAnObject, inMemberName: false)));
            Check(writer.TryWriteError("1.5e3"u8, RpcErrorMapping.GetCode(RpcMessageStatus.InvalidEscape, inMemberName: true), Custom.GetMessageUtf8(RpcMessageStatus.InvalidEscape, inMemberName: true)));
            Check(writer.TryComplete(out bool hasBody));
            if (!hasBody)
            {
                throw new InvalidOperationException("Expected a body.");
            }
        }
    }

    private static void WriteForeign(ArrayBufferWriter<byte> output, int iterations)
    {
        for (int i = 0; i < iterations; i++)
        {
            output.ResetWrittenCount();
            RpcErrorWriter single = new(output);
            Check(single.TryWriteError([], -32700, "Parse error"u8));
            RpcBatchWriter batch = new(output, isBatch: true);
            Check(batch.TryWriteError("2"u8, -32600, "Invalid Request"u8));
            Check(batch.TryComplete(out _));
        }
    }

    private static void Fail(PooledBufferWriter output, int iterations)
    {
        for (int i = 0; i < iterations; i++)
        {
            RpcErrorWriter badId = new(output);
            Expect(RpcWriteStatus.InvalidArgument, badId.TryWriteError("tru"u8, -32600, "m"u8));
            Expect(RpcWriteStatus.InvalidState, badId.TryWriteError([], -32600, "m"u8));
            RpcBatchWriter refused = new(output, isBatch: true);
            Expect(RpcWriteStatus.ResourceExhausted, refused.TryWriteError("1"u8, -32600, "m"u8));
            Expect(RpcWriteStatus.InvalidState, refused.TryComplete(out _));
        }
    }

    private static void Lookups(int iterations)
    {
        int sum = 0;
        for (int i = 0; i < iterations; i++)
        {
            sum += RpcErrorMapping.GetCode(RpcParseStatus.DuplicateId) + RpcErrorMapping.GetHttpStatus(RpcParseStatus.PayloadTimeout);
            sum += RpcErrorMapping.GetCode(RpcMessageStatus.InvalidEscape, inMemberName: true) + RpcErrorMapping.GetHttpStatus(RpcMessageStatus.ArenaExhausted);
            sum += Custom.GetMessageUtf8(RpcParseStatus.InvalidJson).Length + RpcErrorMapping.Default.GetMessageUtf8(RpcMessageStatus.TooFewParams, inMemberName: false).Length;
        }

        if (sum == 0)
        {
            throw new InvalidOperationException("Unreachable: keeps the loop from being removed.");
        }
    }

    private static void Check(RpcWriteStatus status) => Expect(RpcWriteStatus.Success, status);

    private static void Expect(RpcWriteStatus expected, RpcWriteStatus actual)
    {
        if (expected != actual)
        {
            throw new InvalidOperationException($"Expected {expected}, got {actual}.");
        }
    }
}
