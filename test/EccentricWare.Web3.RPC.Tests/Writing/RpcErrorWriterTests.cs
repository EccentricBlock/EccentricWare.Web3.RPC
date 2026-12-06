using System.Buffers;
using System.Text;
using System.Text.Json;
using EccentricWare.Web3.RPC.Buffers;
using EccentricWare.Web3.RPC.Writing;

namespace EccentricWare.Web3.RPC.Tests.Writing;

[TestClass]
public sealed class RpcErrorWriterTests
{
    // §6.7 rows answered with one error object and id null: [], invalid JSON, and more than MaxBatchItems.
    [TestMethod]
    [DataRow(RpcParseStatus.EmptyBatch, """{"jsonrpc":"2.0","id":null,"error":{"code":-32600,"message":"Invalid Request"}}""")]
    [DataRow(RpcParseStatus.InvalidJson, """{"jsonrpc":"2.0","id":null,"error":{"code":-32700,"message":"Parse error"}}""")]
    [DataRow(RpcParseStatus.BatchTooLarge, """{"jsonrpc":"2.0","id":null,"error":{"code":-32005,"message":"Limit exceeded"}}""")]
    public void SingleErrorObjectRows_MatchGoldenBytes(RpcParseStatus status, string expected)
    {
        ArrayBufferWriter<byte> output = new();
        RpcErrorWriter writer = new(output);

        RpcWriteStatus result = writer.TryWriteError([], RpcErrorMapping.GetCode(status), RpcErrorMapping.Default.GetMessageUtf8(status));

        Assert.AreEqual(RpcWriteStatus.Success, result);
        WriterAssert.Golden(expected, output.WrittenSpan);
    }

    [TestMethod]
    [DataRow("1", """{"jsonrpc":"2.0","id":1,"error":{"code":-32601,"message":"m"}}""")]
    [DataRow("null", """{"jsonrpc":"2.0","id":null,"error":{"code":-32601,"message":"m"}}""")]
    [DataRow("\"abc\"", """{"jsonrpc":"2.0","id":"abc","error":{"code":-32601,"message":"m"}}""")]
    [DataRow("1.5e+300", """{"jsonrpc":"2.0","id":1.5e+300,"error":{"code":-32601,"message":"m"}}""")]
    [DataRow("18446744073709551616", """{"jsonrpc":"2.0","id":18446744073709551616,"error":{"code":-32601,"message":"m"}}""")]
    [DataRow("\"\\u0041\\n\"", """{"jsonrpc":"2.0","id":"\u0041\n","error":{"code":-32601,"message":"m"}}""")]
    public void IdToken_IsEchoedByteForByte(string idToken, string expected)
    {
        ArrayBufferWriter<byte> output = new();
        RpcErrorWriter writer = new(output);

        Assert.AreEqual(RpcWriteStatus.Success, writer.TryWriteError(Encoding.UTF8.GetBytes(idToken), -32601, "m"u8));

        WriterAssert.Golden(expected, output.WrittenSpan);
    }

    [TestMethod]
    [DataRow(0, "0")]
    [DataRow(3, "3")]
    [DataRow(-32005, "-32005")]
    [DataRow(int.MinValue, "-2147483648")]
    [DataRow(int.MaxValue, "2147483647")]
    public void Code_IsWrittenAsInvariantDecimal(int code, string expected)
    {
        ArrayBufferWriter<byte> output = new();
        RpcErrorWriter writer = new(output);

        Assert.AreEqual(RpcWriteStatus.Success, writer.TryWriteError([], code, "m"u8));

        WriterAssert.Golden($$$"""{"jsonrpc":"2.0","id":null,"error":{"code":{{{expected}}},"message":"m"}}""", output.WrittenSpan);
    }

    [TestMethod]
    public void Message_IsEscaped_AndRoundTrips()
    {
        byte[] message = [(byte)'"', (byte)'\\', (byte)'/', 0x00, 0x01, 0x0A, 0x1F, 0x20, 0x7F, 0xC3, 0xA9, 0xF0, 0x9F, 0x98, 0x80];
        ArrayBufferWriter<byte> output = new();
        RpcErrorWriter writer = new(output);

        Assert.AreEqual(RpcWriteStatus.Success, writer.TryWriteError([], -32600, message));

        string expectedMessage = "\\\"\\\\/\\u0000\\u0001\\u000a\\u001f \u007f\u00e9\U0001F600";
        WriterAssert.Golden($$$"""{"jsonrpc":"2.0","id":null,"error":{"code":-32600,"message":"{{{expectedMessage}}}"}}""", output.WrittenSpan);
        using JsonDocument document = JsonDocument.Parse(output.WrittenMemory);
        Assert.AreEqual(Encoding.UTF8.GetString(message), document.RootElement.GetProperty("error").GetProperty("message").GetString());
    }

    [TestMethod]
    public void EmptyMessage_IsAnEmptyString()
    {
        ArrayBufferWriter<byte> output = new();
        RpcErrorWriter writer = new(output);

        Assert.AreEqual(RpcWriteStatus.Success, writer.TryWriteError("7"u8, -32603, []));

        WriterAssert.Golden("""{"jsonrpc":"2.0","id":7,"error":{"code":-32603,"message":""}}""", output.WrittenSpan);
    }

    [TestMethod]
    public void Constructor_NullOutput_Throws()
    {
        Assert.ThrowsExactly<ArgumentNullException>(() => { _ = new RpcErrorWriter(null!); });
    }

    [TestMethod]
    public void DefaultWriter_ReturnsInvalidState()
    {
        RpcErrorWriter writer = default;

        Assert.AreEqual(RpcWriteStatus.InvalidState, writer.TryWriteError([], -32600, "m"u8));
        Assert.AreEqual(RpcWriteStatus.InvalidState, writer.TryWriteError([], -32600, "m"u8));
    }

    [TestMethod]
    public void SecondCall_ReturnsInvalidState_AndWritesNothing()
    {
        ArrayBufferWriter<byte> output = new();
        RpcErrorWriter writer = new(output);
        Assert.AreEqual(RpcWriteStatus.Success, writer.TryWriteError([], -32600, "m"u8));
        int written = output.WrittenCount;

        Assert.AreEqual(RpcWriteStatus.InvalidState, writer.TryWriteError([], -32600, "m"u8));
        Assert.AreEqual(written, output.WrittenCount);
    }

    [TestMethod]
    public void InvalidIdToken_ReturnsInvalidArgument_ThenInvalidState()
    {
        ArrayBufferWriter<byte> output = new();
        RpcErrorWriter writer = new(output);

        Assert.AreEqual(RpcWriteStatus.InvalidArgument, writer.TryWriteError("true"u8, -32600, "m"u8));
        Assert.AreEqual(0, output.WrittenCount);
        Assert.AreEqual(RpcWriteStatus.InvalidState, writer.TryWriteError([], -32600, "m"u8));
        Assert.AreEqual(0, output.WrittenCount);
    }

    [TestMethod]
    [DataRow(new byte[] { 0xC3 })]
    [DataRow(new byte[] { 0xC0, 0xAF })]
    [DataRow(new byte[] { 0xED, 0xA0, 0x80 })]
    [DataRow(new byte[] { 0xF4, 0x90, 0x80, 0x80 })]
    [DataRow(new byte[] { 0xFF })]
    public void InvalidUtf8Message_ReturnsInvalidArgument(byte[] message)
    {
        ArrayBufferWriter<byte> output = new();
        RpcErrorWriter writer = new(output);

        Assert.AreEqual(RpcWriteStatus.InvalidArgument, writer.TryWriteError([], -32600, message));
        Assert.AreEqual(0, output.WrittenCount);
        Assert.AreEqual(RpcWriteStatus.InvalidState, writer.TryWriteError([], -32600, "m"u8));
    }

    [TestMethod]
    public void BudgetRefusal_ReturnsResourceExhausted_ThenInvalidState()
    {
        // The writer's first rent is 256 bytes; a 100-byte budget refuses it.
        RpcBufferPool pool = WriterAssert.BudgetPool(100);
        using PooledBufferWriter output = new(pool);
        RpcErrorWriter writer = new(output);

        Assert.AreEqual(RpcWriteStatus.ResourceExhausted, writer.TryWriteError([], -32600, "m"u8));
        Assert.AreEqual(0, output.WrittenCount);
        Assert.AreEqual(0, pool.OutstandingBytes);
        Assert.AreEqual(RpcWriteStatus.InvalidState, writer.TryWriteError([], -32600, "m"u8));
    }

    [TestMethod]
    public void BudgetRefusalOnGrowth_ReturnsResourceExhausted_AndKeepsEarlierBytes()
    {
        RpcBufferPool pool = WriterAssert.BudgetPool(256);
        using PooledBufferWriter output = new(pool);
        "prefix"u8.CopyTo(output.GetSpan(6));
        output.Advance(6);
        RpcErrorWriter writer = new(output);

        Assert.AreEqual(RpcWriteStatus.ResourceExhausted, writer.TryWriteError([], -32600, new byte[300]));
        Assert.AreEqual("prefix", WriterAssert.Text(output.WrittenSpan));
    }

    [TestMethod]
    public void PooledOutput_WithinBudget_Succeeds()
    {
        RpcBufferPool pool = WriterAssert.BudgetPool(256);
        using PooledBufferWriter output = new(pool);
        RpcErrorWriter writer = new(output);

        Assert.AreEqual(RpcWriteStatus.Success, writer.TryWriteError("1"u8, -32600, "Invalid Request"u8));
        WriterAssert.Golden("""{"jsonrpc":"2.0","id":1,"error":{"code":-32600,"message":"Invalid Request"}}""", output.WrittenSpan);
    }

    [TestMethod]
    public void ShortSpanFromAForeignWriter_ReturnsResourceExhausted()
    {
        ShortSpanWriter output = new();
        RpcErrorWriter writer = new(output);

        Assert.AreEqual(RpcWriteStatus.ResourceExhausted, writer.TryWriteError([], -32600, "m"u8));
        Assert.AreEqual(0, output.Advanced);
    }

    /// <summary>An <see cref="IBufferWriter{T}"/> that breaks its contract by returning 4 bytes whatever the hint.</summary>
    private sealed class ShortSpanWriter : IBufferWriter<byte>
    {
        private readonly byte[] _buffer = new byte[4];

        public int Advanced { get; private set; }

        public void Advance(int count) => Advanced += count;

        public Memory<byte> GetMemory(int sizeHint = 0) => _buffer;

        public Span<byte> GetSpan(int sizeHint = 0) => _buffer;
    }
}
