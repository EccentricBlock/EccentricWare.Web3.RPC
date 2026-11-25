using System.Buffers;
using System.Text;
using EccentricWare.Web3.RPC.Buffers;
using EccentricWare.Web3.RPC.Writing;

namespace EccentricWare.Web3.RPC.Tests.Writing;

[TestClass]
public sealed class RpcBatchWriterTests
{
    private const string InvalidRequestNullId = """{"jsonrpc":"2.0","id":null,"error":{"code":-32600,"message":"Invalid Request"}}""";

    /// <summary>
    /// One synthetic batch item as the walk would describe it. <c>IdToken</c> is the exposed raw id, or empty.
    /// <c>Status</c> is the item's own failure, or <c>Success</c>. <c>Offending</c> marks a valid item that a payload-level
    /// status (<c>DuplicateId</c>, <c>MixedBatch</c>) blames.
    /// </summary>
    private readonly record struct Item(string IdToken, RpcMessageStatus Status, bool IsNotification = false, bool Offending = false, bool InMemberName = false);

    // §6.7 row 3 (L646): [1, "a"], non-Strict: two NotAnObject items.
    [TestMethod]
    public void NonObjectItems_GiveAnArrayOfIdNullErrors()
    {
        string expected = $"[{InvalidRequestNullId},{InvalidRequestNullId}]";

        (string text, bool hasBody) = WriteBatch(
            [new Item("", RpcMessageStatus.NotAnObject), new Item("", RpcMessageStatus.NotAnObject)], strict: false, RpcParseStatus.Success);

        Assert.IsTrue(hasBody);
        WriterAssert.Golden(expected, Encoding.UTF8.GetBytes(text));
    }

    // §6.7 row 4 (L647): a one-message batch is still an array. P1 has only error entries, so the message is rejected.
    [TestMethod]
    public void OneMessageBatch_IsAnArrayWithOneElement()
    {
        (string text, bool hasBody) = WriteBatch([new Item("1", RpcMessageStatus.MethodFoldVariant)], strict: false, RpcParseStatus.Success);

        Assert.IsTrue(hasBody);
        WriterAssert.Golden("""[{"jsonrpc":"2.0","id":1,"error":{"code":-32601,"message":"Method not found"}}]""", Encoding.UTF8.GetBytes(text));
    }

    // §6.7 row 5 (L648): only valid notifications: no body at all.
    [TestMethod]
    public void OnlyValidNotifications_GiveNoBody()
    {
        (string text, bool hasBody) = WriteBatch(
            [new Item("", RpcMessageStatus.Success, IsNotification: true), new Item("", RpcMessageStatus.Success, IsNotification: true)],
            strict: false, RpcParseStatus.Success);

        Assert.IsFalse(hasBody);
        Assert.AreEqual("", text);
    }

    // §6.7 row 7 (L650): Strict batch with invalid items.
    [TestMethod]
    public void StrictInvalidItem_MatchesGoldenBytes()
    {
        Item[] items =
        [
            new("1", RpcMessageStatus.Success),                             // valid request: Batch rejected
            new("", RpcMessageStatus.Success, IsNotification: true),        // valid notification: nothing
            new("\"a\"", RpcMessageStatus.InvalidMethod),                   // invalid, id exposed
            new("", RpcMessageStatus.NotAnObject),                          // invalid, no id
            new("", RpcMessageStatus.MissingMethod),                        // invalid id-less item: id null (plan §5 item 2)
            new("3", RpcMessageStatus.TooFewParams),                        // invalid params keep their own code
            new("4", RpcMessageStatus.InvalidEscape),                       // escape in a value, the method included: -32602
            new("5", RpcMessageStatus.InvalidEscape, InMemberName: true),   // escape in a member name: -32600
        ];
        string expected =
            "[" +
            """{"jsonrpc":"2.0","id":1,"error":{"code":-32600,"message":"Batch rejected"}},""" +
            """{"jsonrpc":"2.0","id":"a","error":{"code":-32600,"message":"Invalid Request"}},""" +
            InvalidRequestNullId + "," +
            InvalidRequestNullId + "," +
            """{"jsonrpc":"2.0","id":3,"error":{"code":-32602,"message":"Invalid params"}},""" +
            """{"jsonrpc":"2.0","id":4,"error":{"code":-32602,"message":"Invalid params"}},""" +
            """{"jsonrpc":"2.0","id":5,"error":{"code":-32600,"message":"Invalid Request"}}""" +
            "]";

        (string text, bool hasBody) = WriteBatch(items, strict: true, RpcParseStatus.InvalidItem);

        Assert.IsTrue(hasBody);
        WriterAssert.Golden(expected, Encoding.UTF8.GetBytes(text));
    }

    // §20 Q2: DuplicateId uses the Strict InvalidItem framing. Synthetic assumption: both items sharing the id offend.
    [TestMethod]
    public void DuplicateId_UsesTheInvalidItemFraming()
    {
        Item[] items =
        [
            new("1", RpcMessageStatus.Success, Offending: true),
            new("1", RpcMessageStatus.Success, Offending: true),
            new("2", RpcMessageStatus.Success),
            new("", RpcMessageStatus.Success, IsNotification: true),
        ];
        string expected =
            "[" +
            """{"jsonrpc":"2.0","id":1,"error":{"code":-32600,"message":"Invalid Request"}},""" +
            """{"jsonrpc":"2.0","id":1,"error":{"code":-32600,"message":"Invalid Request"}},""" +
            """{"jsonrpc":"2.0","id":2,"error":{"code":-32600,"message":"Batch rejected"}}""" +
            "]";

        (string text, bool hasBody) = WriteBatch(items, strict: true, RpcParseStatus.DuplicateId);

        Assert.IsTrue(hasBody);
        WriterAssert.Golden(expected, Encoding.UTF8.GetBytes(text));
    }

    // §20 Q2: MixedBatch uses the same framing. The response-shaped item is ForbiddenMember in a request (I12).
    [TestMethod]
    public void MixedBatch_UsesTheInvalidItemFraming()
    {
        Item[] items =
        [
            new("1", RpcMessageStatus.Success),
            new("2", RpcMessageStatus.ForbiddenMember),
            new("", RpcMessageStatus.Success, IsNotification: true),
        ];
        string expected =
            "[" +
            """{"jsonrpc":"2.0","id":1,"error":{"code":-32600,"message":"Batch rejected"}},""" +
            """{"jsonrpc":"2.0","id":2,"error":{"code":-32600,"message":"Invalid Request"}}""" +
            "]";

        (string text, bool hasBody) = WriteBatch(items, strict: true, RpcParseStatus.MixedBatch);

        Assert.IsTrue(hasBody);
        WriterAssert.Golden(expected, Encoding.UTF8.GetBytes(text));
    }

    [TestMethod]
    public void SingleMode_WritesOneObjectWithoutBrackets()
    {
        ArrayBufferWriter<byte> output = new();
        RpcBatchWriter writer = new(output, isBatch: false);

        Assert.AreEqual(RpcWriteStatus.Success, writer.TryWriteError("\"x\""u8, -32602, "Invalid params"u8));
        Assert.AreEqual(RpcWriteStatus.Success, writer.TryComplete(out bool hasBody));

        Assert.IsTrue(hasBody);
        WriterAssert.Golden("""{"jsonrpc":"2.0","id":"x","error":{"code":-32602,"message":"Invalid params"}}""", output.WrittenSpan);
    }

    [TestMethod]
    public void SingleMode_WithNoEntry_HasNoBody()
    {
        ArrayBufferWriter<byte> output = new();
        RpcBatchWriter writer = new(output, isBatch: false);

        Assert.AreEqual(RpcWriteStatus.Success, writer.TryComplete(out bool hasBody));

        Assert.IsFalse(hasBody);
        Assert.AreEqual(0, output.WrittenCount);
    }

    [TestMethod]
    public void SingleMode_SecondEntry_ReturnsInvalidState_AndFaults()
    {
        ArrayBufferWriter<byte> output = new();
        RpcBatchWriter writer = new(output, isBatch: false);
        Assert.AreEqual(RpcWriteStatus.Success, writer.TryWriteError([], -32600, "m"u8));
        int written = output.WrittenCount;

        Assert.AreEqual(RpcWriteStatus.InvalidState, writer.TryWriteError([], -32600, "m"u8));
        Assert.AreEqual(RpcWriteStatus.InvalidState, writer.TryComplete(out bool hasBody));
        Assert.IsFalse(hasBody);
        Assert.AreEqual(written, output.WrittenCount);
    }

    [TestMethod]
    public void Constructor_NullOutput_Throws()
    {
        Assert.ThrowsExactly<ArgumentNullException>(() => { _ = new RpcBatchWriter(null!, isBatch: true); });
    }

    [TestMethod]
    public void DefaultWriter_ReturnsInvalidState_OnEveryCall()
    {
        RpcBatchWriter writer = default;

        Assert.AreEqual(RpcWriteStatus.InvalidState, writer.TryWriteError([], -32600, "m"u8));
        Assert.AreEqual(RpcWriteStatus.InvalidState, writer.TryComplete(out bool hasBody));
        Assert.IsFalse(hasBody);
        Assert.AreEqual(RpcWriteStatus.InvalidState, writer.TryComplete(out _));
    }

    [TestMethod]
    public void AfterComplete_EveryCallReturnsInvalidState()
    {
        ArrayBufferWriter<byte> output = new();
        RpcBatchWriter writer = new(output, isBatch: true);
        Assert.AreEqual(RpcWriteStatus.Success, writer.TryWriteError([], -32600, "m"u8));
        Assert.AreEqual(RpcWriteStatus.Success, writer.TryComplete(out _));
        string completed = WriterAssert.Text(output.WrittenSpan);

        Assert.AreEqual(RpcWriteStatus.InvalidState, writer.TryWriteError([], -32600, "m"u8));
        Assert.AreEqual(RpcWriteStatus.InvalidState, writer.TryComplete(out bool hasBody));
        Assert.IsFalse(hasBody);
        Assert.AreEqual(completed, WriterAssert.Text(output.WrittenSpan));
        WriterAssert.ValidJson(output.WrittenSpan);
    }

    [TestMethod]
    [DataRow("tru")]
    [DataRow("{}")]
    [DataRow(" 1")]
    [DataRow("\"open")]
    public void InvalidArgument_FaultsTheWriter(string badId)
    {
        ArrayBufferWriter<byte> output = new();
        RpcBatchWriter writer = new(output, isBatch: true);
        Assert.AreEqual(RpcWriteStatus.Success, writer.TryWriteError("1"u8, -32600, "m"u8));
        string before = WriterAssert.Text(output.WrittenSpan);

        Assert.AreEqual(RpcWriteStatus.InvalidArgument, writer.TryWriteError(Encoding.UTF8.GetBytes(badId), -32600, "m"u8));
        Assert.AreEqual(before, WriterAssert.Text(output.WrittenSpan));
        Assert.AreEqual(RpcWriteStatus.InvalidState, writer.TryWriteError("2"u8, -32600, "m"u8));
        Assert.AreEqual(RpcWriteStatus.InvalidState, writer.TryComplete(out bool hasBody));
        Assert.IsFalse(hasBody);
        Assert.AreEqual(before, WriterAssert.Text(output.WrittenSpan));
    }

    [TestMethod]
    public void BudgetRefusalMidBatch_ReturnsResourceExhausted_AndLeavesWholeEntries()
    {
        RpcBufferPool pool = WriterAssert.BudgetPool(256);
        using PooledBufferWriter output = new(pool);
        RpcBatchWriter writer = new(output, isBatch: true);

        RpcWriteStatus status;
        int entries = 0;
        while ((status = writer.TryWriteError("1"u8, -32600, "Invalid Request"u8)) == RpcWriteStatus.Success)
        {
            entries++;
        }

        Assert.AreEqual(RpcWriteStatus.ResourceExhausted, status);
        Assert.IsGreaterThan(0, entries);
        Assert.AreEqual(256, pool.OutstandingBytes);
        Assert.AreEqual(RpcWriteStatus.InvalidState, writer.TryWriteError("1"u8, -32600, "m"u8));
        Assert.AreEqual(RpcWriteStatus.InvalidState, writer.TryComplete(out bool hasBody));
        Assert.IsFalse(hasBody);

        // The output holds whole entries only: closing it by hand gives valid JSON with every written entry.
        string text = WriterAssert.Text(output.WrittenSpan) + "]";
        WriterAssert.ValidJson(Encoding.UTF8.GetBytes(text));
        using System.Text.Json.JsonDocument document = System.Text.Json.JsonDocument.Parse(text);
        Assert.AreEqual(entries, document.RootElement.GetArrayLength());
    }

    [TestMethod]
    [DataRow(1)]
    [DataRow(2)]
    public void TightBudget_ClosesEveryAcceptedBatch_WithoutANewRent(int entryCount)
    {
        // Sweep entry sizes across a 256-byte budget. Whenever the writer accepts every entry, "]" must fit without a
        // new rent, including the tightest case, where "[", the entries and "]" fill the whole budget. Without the
        // reserved byte, the size at which the entries alone fill 256 bytes would be accepted and "]" refused.
        int closed = 0;
        int largest = 0;
        for (int length = 1; length < 256; length++)
        {
            RpcBufferPool pool = WriterAssert.BudgetPool(256);
            using PooledBufferWriter output = new(pool);
            RpcBatchWriter writer = new(output, isBatch: true);
            byte[] message = Encoding.ASCII.GetBytes(new string('m', length));
            bool accepted = true;
            for (int i = 0; i < entryCount && accepted; i++)
            {
                // Only the first entry varies, so every total length is reachable.
                accepted = writer.TryWriteError([], -32600, i == 0 ? message : "m"u8) == RpcWriteStatus.Success;
            }

            if (!accepted)
            {
                continue;
            }

            Assert.AreEqual(RpcWriteStatus.Success, writer.TryComplete(out bool hasBody), $"Message length {length}.");
            Assert.IsTrue(hasBody);
            Assert.AreEqual(256, pool.OutstandingBytes);
            using System.Text.Json.JsonDocument document = System.Text.Json.JsonDocument.Parse(output.WrittenSpan.ToArray());
            Assert.AreEqual(entryCount, document.RootElement.GetArrayLength());
            closed++;
            largest = Math.Max(largest, output.WrittenCount);
        }

        Assert.IsGreaterThan(0, closed);
        Assert.AreEqual(256, largest, "The sweep must reach a batch that leaves no room beyond its entries and \"]\".");
    }

    [TestMethod]
    public void EntryFillingTheLastReservedByte_IsRefused_AndLeavesWholeEntries()
    {
        // "[" plus an entry of 256 bytes would leave no byte for "]", so the batch writer refuses the entry itself.
        int baseLength = EntryLength(messageLength: 0) + 1;
        byte[] message = Encoding.ASCII.GetBytes(new string('m', 256 - baseLength));
        RpcBufferPool pool = WriterAssert.BudgetPool(256);
        using PooledBufferWriter output = new(pool);
        RpcBatchWriter writer = new(output, isBatch: true);

        Assert.AreEqual(RpcWriteStatus.ResourceExhausted, writer.TryWriteError([], -32600, message));
        Assert.AreEqual(0, output.WrittenCount);
        Assert.AreEqual(RpcWriteStatus.InvalidState, writer.TryComplete(out bool hasBody));
        Assert.IsFalse(hasBody);
    }

    [TestMethod]
    public void ExceptionFromAForeignOutput_FaultsTheWriter()
    {
        ThrowingWriter output = new();
        RpcBatchWriter writer = new(output, isBatch: true);

        bool threw = false;
        try
        {
            writer.TryWriteError([], -32600, "m"u8);
        }
        catch (InvalidOperationException)
        {
            threw = true;
        }

        Assert.IsTrue(threw);
        output.Throw = false;
        Assert.AreEqual(RpcWriteStatus.InvalidState, writer.TryWriteError([], -32600, "m"u8));
        Assert.AreEqual(RpcWriteStatus.InvalidState, writer.TryComplete(out bool hasBody));
        Assert.IsFalse(hasBody);
        Assert.AreEqual(0, output.Advanced);
    }

    [TestMethod]
    public void LargeBatch_InRequestOrder_IsValidJson()
    {
        ArrayBufferWriter<byte> output = new();
        RpcBatchWriter writer = new(output, isBatch: true);
        for (int i = 0; i < 100; i++)
        {
            Assert.AreEqual(RpcWriteStatus.Success, writer.TryWriteError(Encoding.ASCII.GetBytes(i.ToString(System.Globalization.CultureInfo.InvariantCulture)), -32600, "m"u8));
        }

        Assert.AreEqual(RpcWriteStatus.Success, writer.TryComplete(out bool hasBody));
        Assert.IsTrue(hasBody);
        using System.Text.Json.JsonDocument document = System.Text.Json.JsonDocument.Parse(output.WrittenMemory);
        Assert.AreEqual(100, document.RootElement.GetArrayLength());
        for (int i = 0; i < 100; i++)
        {
            Assert.AreEqual(i, document.RootElement[i].GetProperty("id").GetInt32());
        }
    }

    /// <summary>
    /// Applies the §6.7 and §20 Q2 framing rules to synthetic items with the writer primitives, as the deferred
    /// envelope-driven writer will: notifications get nothing; failing or offending items get their own error;
    /// other valid requests in a rejected Strict batch get -32600 "Batch rejected".
    /// </summary>
    private static (string Text, bool HasBody) WriteBatch(Item[] items, bool strict, RpcParseStatus payloadStatus)
    {
        ArrayBufferWriter<byte> output = new();
        RpcBatchWriter writer = new(output, isBatch: true);
        foreach (Item item in items)
        {
            if (item.Status == RpcMessageStatus.Success && item.IsNotification)
            {
                continue;
            }

            byte[] id = Encoding.UTF8.GetBytes(item.IdToken);
            RpcWriteStatus status;
            if (item.Status != RpcMessageStatus.Success)
            {
                status = writer.TryWriteError(id, RpcErrorMapping.GetCode(item.Status, item.InMemberName), RpcErrorMapping.Default.GetMessageUtf8(item.Status, item.InMemberName));
            }
            else if (item.Offending)
            {
                status = writer.TryWriteError(id, RpcErrorMapping.GetCode(payloadStatus), RpcErrorMapping.Default.GetMessageUtf8(payloadStatus));
            }
            else
            {
                Assert.IsTrue(strict, "A valid request in a non-Strict batch would be forwarded, which P1 cannot write.");
                status = writer.TryWriteError(id, (int)RpcErrorCode.InvalidRequest, RpcErrorMapping.BatchRejectedMessageUtf8);
            }

            Assert.AreEqual(RpcWriteStatus.Success, status);
        }

        Assert.AreEqual(RpcWriteStatus.Success, writer.TryComplete(out bool hasBody));
        return (WriterAssert.Text(output.WrittenSpan), hasBody);
    }

    /// <summary>A foreign output whose <see cref="GetSpan"/> throws while <see cref="Throw"/> is set.</summary>
    private sealed class ThrowingWriter : IBufferWriter<byte>
    {
        private readonly byte[] _buffer = new byte[4096];

        public bool Throw { get; set; } = true;

        public int Advanced { get; private set; }

        public void Advance(int count) => Advanced += count;

        public Memory<byte> GetMemory(int sizeHint = 0) => Throw ? throw new InvalidOperationException("Output failed.") : _buffer;

        public Span<byte> GetSpan(int sizeHint = 0) => Throw ? throw new InvalidOperationException("Output failed.") : _buffer;
    }

    private static int EntryLength(int messageLength)
    {
        ArrayBufferWriter<byte> output = new();
        RpcErrorWriter writer = new(output);
        Assert.AreEqual(RpcWriteStatus.Success, writer.TryWriteError([], -32600, new byte[messageLength]));
        return output.WrittenCount;
    }
}
