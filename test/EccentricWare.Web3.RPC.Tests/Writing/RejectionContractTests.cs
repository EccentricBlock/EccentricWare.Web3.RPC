using System.Buffers;
using System.Text;
using EccentricWare.Web3.RPC.Buffers;
using EccentricWare.Web3.RPC.Parsing;
using EccentricWare.Web3.RPC.Tests.Envelope;
using EccentricWare.Web3.RPC.Tests.Parser;
using EccentricWare.Web3.RPC.Writing;
using static EccentricWare.Web3.RPC.Tests.Writing.RejectionKit;

namespace EccentricWare.Web3.RPC.Tests.Writing;

/// <summary>
/// The caller-facing contract of <see cref="RpcErrorWriter.TryWriteRejection"/>: caller errors, mismatched inputs,
/// output refusal, and the writer's own §7.1 guard on states a real parse cannot produce.
/// </summary>
[TestClass]
public sealed class RejectionContractTests
{
    private static ReadOnlySpan<byte> Payload => """[{"jsonrpc":"2.0","id":1,"method":"m"}]"""u8;

    [TestMethod]
    public void NullMappingOrOutput_Throws()
    {
        using Parsed parsed = ParserKit.Parse("[]");
        ArrayBufferWriter<byte> output = new();

        Assert.ThrowsExactly<ArgumentNullException>(() => RpcErrorWriter.TryWriteRejection(parsed.Envelope, parsed.Returned, null!, output, out _, out _));
        Assert.ThrowsExactly<ArgumentNullException>(() => RpcErrorWriter.TryWriteRejection(parsed.Envelope, parsed.Returned, RpcErrorMapping.Default, null!, out _, out _));
    }

    [TestMethod]
    public void DisposedEnvelope_Throws()
    {
        Parsed parsed = ParserKit.Parse("[]");
        RpcEnvelope envelope = parsed.Envelope;
        parsed.Dispose();

        Assert.ThrowsExactly<ObjectDisposedException>(() => RpcErrorWriter.TryWriteRejection(envelope, RpcParseStatus.EmptyBatch, RpcErrorMapping.Default, new ArrayBufferWriter<byte>(), out _, out _));
    }

    [TestMethod]
    [DataRow(RpcParseStatus.Success)]
    [DataRow((RpcParseStatus)8)]
    [DataRow((RpcParseStatus)255)]
    public void DefaultEnvelope_WithSuccessOrAnUndefinedStatus_IsInvalidArgument(RpcParseStatus status)
    {
        AssertNothingWritten(RpcWriteStatus.InvalidArgument, default, status);
    }

    [TestMethod]
    public void ValidEnvelope_WithAnotherStatus_IsInvalidArgument()
    {
        using Parsed parsed = ParserKit.Parse("[]");

        AssertNothingWritten(RpcWriteStatus.InvalidArgument, parsed.Envelope, RpcParseStatus.InvalidJson);
        AssertNothingWritten(RpcWriteStatus.InvalidArgument, parsed.Envelope, RpcParseStatus.Success);
    }

    [TestMethod]
    public void ResponseEnvelope_IsInvalidArgument()
    {
        RpcBufferPool pool = EnvelopeTestKit.NewPool();
        EnvelopeState state = EnvelopeState.Rent(pool, RpcDirection.ServerToClient, EnvelopeTestKit.Context, 1 << 16);
        state.Status = RpcParseStatus.InvalidJson;
        using RpcEnvelope envelope = state.CreateEnvelope();

        AssertNothingWritten(RpcWriteStatus.InvalidArgument, envelope, RpcParseStatus.InvalidJson);
    }

    [TestMethod]
    public void FullySuccessfulEnvelope_IsNotRejected_AndWritesNothing()
    {
        using Parsed parsed = ParserKit.Parse("""{"jsonrpc":"2.0","id":1,"method":"m"}""");

        AssertNothingWritten(RpcWriteStatus.Success, parsed.Envelope, parsed.Returned);
    }

    [TestMethod]
    public void SuccessWithNoMessages_IsInvalidArgument()
    {
        RpcBufferPool pool = EnvelopeTestKit.NewPool();
        using RpcEnvelope envelope = EnvelopeTestKit.Rent(pool, Payload).CreateEnvelope();

        AssertNothingWritten(RpcWriteStatus.InvalidArgument, envelope, RpcParseStatus.Success);
    }

    // §7.1: after a syntax error no id is exposed. The walk keeps no messages then; the writer also refuses to frame
    // per item for any status other than the three batch statuses, so a message left behind could not leak its id.
    [TestMethod]
    [DataRow(RpcParseStatus.InvalidJson, -32700)]
    [DataRow(RpcParseStatus.TrailingContent, -32700)]
    [DataRow(RpcParseStatus.BatchTooLarge, -32005)]
    public void NonBatchStatus_WithAMessageLeftBehind_StillWritesIdNull(RpcParseStatus status, int code)
    {
        using RpcEnvelope envelope = StateWithOneRequest(status, isBatch: true);
        string message = code == -32700 ? "Parse error" : "Limit exceeded";

        Rejection rejection = WriteState(envelope, status);

        Assert.AreEqual(RpcWriteStatus.Success, rejection.Status);
        WriterAssert.Golden(E("null", code, message), Encoding.UTF8.GetBytes(rejection.Body));
    }

    [TestMethod]
    public void BatchStatus_OnANonBatchEnvelope_WritesOneIdNullError()
    {
        using RpcEnvelope envelope = StateWithOneRequest(RpcParseStatus.InvalidItem, isBatch: false);

        Rejection rejection = WriteState(envelope, RpcParseStatus.InvalidItem);

        Assert.AreEqual(RpcWriteStatus.Success, rejection.Status);
        WriterAssert.Golden(E("null", -32600, "Invalid Request"), Encoding.UTF8.GetBytes(rejection.Body));
    }

    // Envelopes no parse produces, which the writer cannot frame: each is refused with InvalidArgument and rejected, never reported as
    // "not rejected" (which would tell the caller to forward) nor as the batch writer's InvalidState.
    [TestMethod]
    public void ExposedIdThatFailsTheIdCheck_IsInvalidArgument()
    {
        RpcMessage invalidId = EnvelopeTestKit.Message(id: new JsonRange(1, 1), kind: RpcMessageKind.Invalid, status: RpcMessageStatus.MissingMethod);
        using RpcEnvelope envelope = StateWith(RpcParseStatus.Success, isBatch: true, invalidId);

        Rejection rejection = WriteState(envelope, RpcParseStatus.Success);

        Assert.AreEqual(RpcWriteStatus.InvalidArgument, rejection.Status, "the id token is '{'");
        Assert.IsTrue(rejection.Rejected, "a failure fails closed: do not forward");
        Assert.AreEqual(0, rejection.HttpStatus);
    }

    [TestMethod]
    public void NonBatchEnvelope_WithTwoFailedMessages_IsInvalidArgument()
    {
        RpcMessage failed = EnvelopeTestKit.Message(kind: RpcMessageKind.Invalid, status: RpcMessageStatus.MissingMethod);
        using RpcEnvelope envelope = StateWith(RpcParseStatus.Success, isBatch: false, failed, failed);

        Rejection rejection = WriteState(envelope, RpcParseStatus.Success);

        Assert.AreEqual(RpcWriteStatus.InvalidArgument, rejection.Status);
        Assert.IsTrue(rejection.Rejected, "a failure fails closed: do not forward");
        Assert.AreEqual(0, rejection.HttpStatus);
    }

    [TestMethod]
    public void BatchStatus_WithNothingToAnswer_IsInvalidArgument()
    {
        RpcMessage notification = EnvelopeTestKit.Message(kind: RpcMessageKind.Notification);
        using RpcEnvelope envelope = StateWith(RpcParseStatus.InvalidItem, isBatch: true, notification);

        Rejection rejection = WriteState(envelope, RpcParseStatus.InvalidItem);

        Assert.AreEqual(RpcWriteStatus.InvalidArgument, rejection.Status);
        Assert.IsTrue(rejection.Rejected, "a failure fails closed: do not forward");
        Assert.AreEqual(0, rejection.HttpStatus);
    }

    [TestMethod]
    [DataRow("[]")]
    [DataRow("""[{"jsonrpc":"2.0","id":1,"method":"m"},{"jsonrpc":"2.0","id":2}]""")]
    [DataRow("""{"jsonrpc":"2.0","id":1}""")]
    public void RefusingOutput_GivesResourceExhausted_WithNoBodyOrHttpStatus(string json)
    {
        using Parsed parsed = ParserKit.Parse(json);
        RpcBufferPool refusing = WriterAssert.BudgetPool(16);
        using PooledBufferWriter output = new(refusing);

        RpcWriteStatus status = RpcErrorWriter.TryWriteRejection(parsed.Envelope, parsed.Returned, RpcErrorMapping.Default, output, out bool rejected, out int httpStatus);

        Assert.AreEqual(RpcWriteStatus.ResourceExhausted, status);
        Assert.IsTrue(rejected, "a refused output fails closed: do not forward");
        Assert.AreEqual(0, httpStatus);
    }

    // Review finding: a caller can be made to see a refused output (a large rejection under a tight budget). One that
    // branches on `rejected` alone must not forward the rejected payload.
    [TestMethod]
    [DataRow("{", RpcParseStatus.InvalidJson)]
    [DataRow("", RpcParseStatus.PayloadEmpty)]
    [DataRow("[1,2]", RpcParseStatus.InvalidItem)]
    public void ResourceExhausted_OnARejectedPayload_IsRejectedWithNoBody(string json, RpcParseStatus expected)
    {
        using Parsed parsed = ParserKit.Parse(json);
        Assert.AreEqual(expected, parsed.Returned);
        using PooledBufferWriter output = new(WriterAssert.BudgetPool(16));

        RpcWriteStatus status = RpcErrorWriter.TryWriteRejection(parsed.Envelope, parsed.Returned, RpcErrorMapping.Default, output, out bool rejected, out int httpStatus);

        Assert.AreEqual(RpcWriteStatus.ResourceExhausted, status);
        Assert.IsTrue(rejected, "do not forward");
        Assert.AreEqual(0, httpStatus);
    }

    [TestMethod]
    [DataRow(true, RpcParseStatus.Success, DisplayName = "default envelope with Success")]
    [DataRow(false, RpcParseStatus.InvalidJson, DisplayName = "valid envelope, mismatched status")]
    public void InvalidArgument_IsRejectedWithNoBody(bool defaultEnvelope, RpcParseStatus status)
    {
        using Parsed parsed = ParserKit.Parse("""{"jsonrpc":"2.0","id":1,"method":"m"}""");
        RpcEnvelope envelope = defaultEnvelope ? default : parsed.Envelope;
        ArrayBufferWriter<byte> output = new();

        RpcWriteStatus result = RpcErrorWriter.TryWriteRejection(envelope, status, RpcErrorMapping.Default, output, out bool rejected, out int httpStatus);

        Assert.AreEqual(RpcWriteStatus.InvalidArgument, result);
        Assert.IsTrue(rejected, "do not forward");
        Assert.AreEqual(0, httpStatus);
        Assert.AreEqual(0, output.WrittenCount);
    }

    // The contract in one sweep: rejected = false only with Success, and then nothing was written.
    [TestMethod]
    public void RejectedIsFalse_OnlyOnSuccess_WithNothingWritten()
    {
        string[] payloads =
        [
            "", " ", "{", "[]", "[1]", "{}", "x",
            """{"jsonrpc":"2.0","id":1,"method":"m"}""",
            """{"jsonrpc":"2.0","id":1}""",
            """[{"jsonrpc":"2.0","id":1,"method":"m"},{"jsonrpc":"2.0","id":2}]""",
            """[{"jsonrpc":"2.0","method":"m"}]""",
        ];
        int notRejected = 0;
        foreach (RpcParserOptions options in new[] { ParserKit.Strict, ParserKit.Compatible })
        {
            foreach (string json in payloads)
            {
                using Parsed parsed = ParserKit.Parse(ParserKit.Parser(options), ParserKit.Utf8(json));
                foreach (long budget in new[] { 16L, long.MaxValue })
                {
                    using PooledBufferWriter output = new(WriterAssert.BudgetPool(budget));
                    RpcWriteStatus status = RpcErrorWriter.TryWriteRejection(parsed.Envelope, parsed.Returned, RpcErrorMapping.Default, output, out bool rejected, out _);
                    if (!rejected)
                    {
                        notRejected++;
                        Assert.AreEqual(RpcWriteStatus.Success, status, json);
                        Assert.AreEqual(0, output.WrittenCount, json);
                    }
                    else if (status != RpcWriteStatus.Success)
                    {
                        Assert.AreEqual(RpcWriteStatus.ResourceExhausted, status, json);
                        Assert.AreEqual(16L, budget, json);
                    }
                }
            }
        }

        Assert.IsGreaterThan(0, notRejected, "the sweep includes payloads with something to forward");
    }

    [TestMethod]
    public void TheEnvelopeIsUnchanged_AndStaysUsable()
    {
        using Parsed parsed = ParserKit.Parse("""[{"jsonrpc":"2.0","id":1,"method":"m"},{"jsonrpc":"2.0","id":2}]""");
        Rejection first = Write(parsed);
        Rejection second = Write(parsed);

        Assert.AreEqual(first, second);
        Assert.AreEqual(RpcParseStatus.InvalidItem, parsed.Envelope.Status);
        Assert.AreEqual(2, parsed.Count);
    }

    private static RpcEnvelope StateWithOneRequest(RpcParseStatus status, bool isBatch)
    {
        RpcBufferPool pool = EnvelopeTestKit.NewPool();
        EnvelopeState state = EnvelopeTestKit.Rent(pool, Payload);
        state.AddMessage(EnvelopeTestKit.Message(
            range: EnvelopeTestKit.RangeOf(Payload, """{"jsonrpc":"2.0","id":1,"method":"m"}"""),
            method: EnvelopeTestKit.RangeOf(Payload, "m\"}"),
            id: EnvelopeTestKit.RangeOf(Payload, "1"),
            idKind: RpcIdKind.Integer));
        state.Status = status;
        state.IsBatch = isBatch;
        return state.CreateEnvelope();
    }

    private static RpcEnvelope StateWith(RpcParseStatus status, bool isBatch, params RpcMessage[] messages)
    {
        RpcBufferPool pool = EnvelopeTestKit.NewPool();
        EnvelopeState state = EnvelopeTestKit.Rent(pool, Payload);
        foreach (RpcMessage message in messages)
        {
            state.AddMessage(message);
        }

        state.Status = status;
        state.IsBatch = isBatch;
        return state.CreateEnvelope();
    }

    private static Rejection WriteState(RpcEnvelope envelope, RpcParseStatus status)
    {
        ArrayBufferWriter<byte> output = new();
        RpcWriteStatus result = RpcErrorWriter.TryWriteRejection(envelope, status, RpcErrorMapping.Default, output, out bool rejected, out int httpStatus);
        return new Rejection(result, Encoding.UTF8.GetString(output.WrittenSpan), rejected, httpStatus);
    }

    private static void AssertNothingWritten(RpcWriteStatus expected, RpcEnvelope envelope, RpcParseStatus status)
    {
        // Nothing written: "not rejected" only on Success; every failure fails closed.
        Assert.AreEqual(new Rejection(expected, string.Empty, expected != RpcWriteStatus.Success, 0), WriteState(envelope, status));
    }
}
