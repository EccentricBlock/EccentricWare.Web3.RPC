using System.Buffers;
using System.Text;
using EccentricWare.Web3.RPC.Buffers;
using EccentricWare.Web3.RPC.Diagnostics;
using EccentricWare.Web3.RPC.Parsing;
using EccentricWare.Web3.RPC.Tests.Envelope;
using EccentricWare.Web3.RPC.Tests.Ingest;
using EccentricWare.Web3.RPC.Writing;

namespace EccentricWare.Web3.RPC.Tests.Parser;

/// <summary>
/// The §7.1 contract on all four public entry points: the return value is <c>error.Status</c>, the envelope is valid
/// whenever ingest succeeded and <c>default</c> otherwise, exchange ids are allocated for 0, and every source gives
/// the same envelope.
/// </summary>
[TestClass]
public sealed class RpcParserTests
{
    private const string Batch = """[{"jsonrpc":"2.0","id":1,"method":"eth_call","params":[{"to":"0x01"},"latest"]},{"jsonrpc":"2.0","method":"n"},2,{"jsonrpc":"2.0","id":"q","method":5}]""";

    public static IEnumerable<object[]> Entries => ParserKit.AllEntries.Select(e => new object[] { e });

    [TestMethod]
    public void Constructor_RejectsNull()
    {
        RpcOptions options = ParserKit.Options();
        Assert.ThrowsExactly<ArgumentNullException>(() => new RpcParser(null!, ParserKit.Registry));
        Assert.ThrowsExactly<ArgumentNullException>(() => new RpcParser(options, null!));
    }

    [TestMethod]
    [DynamicData(nameof(Entries))]
    public async Task EveryEntryPoint_ParsesABatchToTheSameEnvelope(Entry entry)
    {
        RpcBufferPool pool = EnvelopeTestKit.NewPool();
        RpcParser parser = ParserKit.Parser(ParserKit.Compatible, pool);
        byte[] payload = ParserKit.Utf8(Batch);
        using (Parsed p = await ParserKit.ParseAsync(parser, payload, entry))
        {
            Assert.AreEqual(RpcParseStatus.Success, p.Returned);
            Assert.AreEqual(p.Returned, p.Error.Status, "the return value is error.Status");
            Assert.IsTrue(p.Envelope.IsValid);
            Assert.IsTrue(p.Envelope.IsBatch);
            Assert.AreEqual(RpcDirection.ClientToServer, p.Envelope.Direction);
            Assert.AreEqual(RpcProtocol.Evm, p.Envelope.Protocol);
            Assert.AreEqual(RpcTransportKind.Http, p.Envelope.Transport);
            Assert.AreEqual(ParserKit.Context.ExchangeId, p.Envelope.ExchangeId);
            Assert.AreEqual(entry == Entry.Borrowed, (p.Envelope.Flags & RpcEnvelopeFlags.Borrowed) != 0);
            Assert.AreEqual(payload.Length, p.Envelope.PayloadLength);
            Assert.AreEqual(Fingerprint(ParserKit.Parse(Batch, ParserKit.Compatible)), Fingerprint(p));
        }

        Assert.AreEqual(0, pool.OutstandingBytes);
    }

    [TestMethod]
    [DynamicData(nameof(Entries))]
    public async Task EveryEntryPoint_ParsesASingleCall(Entry entry)
    {
        RpcParser parser = ParserKit.Parser();
        using Parsed p = await ParserKit.ParseAsync(parser, ParserKit.Utf8("""{"jsonrpc":"2.0","id":7,"method":"eth_chainId"}"""), entry);
        Assert.AreEqual(RpcParseStatus.Success, p.Returned);
        Assert.IsFalse(p.Envelope.IsBatch);
        Assert.AreEqual(1, p.Count);
        Assert.AreEqual("7", p.Id(0));
        Assert.AreEqual("eth_chainId", p.Method(0));
        Assert.AreEqual(Methods.RpcMethodFlags.Unlisted, p[0].MethodFlags);
    }

    [TestMethod]
    [DynamicData(nameof(Entries))]
    public async Task WalkFailures_ReturnAValidEnvelope(Entry entry)
    {
        RpcParser parser = ParserKit.Parser();
        using Parsed p = await ParserKit.ParseAsync(parser, ParserKit.Utf8("""[{"jsonrpc":"2.0","id":1,"method":"a"}] x"""), entry);
        Assert.AreEqual(RpcParseStatus.TrailingContent, p.Returned);
        Assert.AreEqual(p.Returned, p.Error.Status);
        Assert.IsTrue(p.Envelope.IsValid, "ingest succeeded, so the caller owns an envelope (§7.1)");
        Assert.AreEqual(RpcParseStatus.TrailingContent, p.Envelope.Status);
        Assert.AreEqual(0, p.Count);
    }

    [TestMethod]
    [DynamicData(nameof(Entries))]
    public async Task IngestFailures_ReturnADefaultEnvelope(Entry entry)
    {
        RpcParser parser = ParserKit.Parser(ParserKit.WithLimits(ParserKit.Strict, l => l with { MaxPayloadBytes = 16 }));
        Parsed tooLarge = await ParserKit.ParseAsync(parser, ParserKit.Utf8("""{"jsonrpc":"2.0","id":1,"method":"a"}"""), entry);
        Assert.AreEqual(RpcParseStatus.PayloadTooLarge, tooLarge.Returned);
        Assert.AreEqual(tooLarge.Returned, tooLarge.Error.Status);
        Assert.AreEqual(-1, tooLarge.Error.MessageIndex);
        Assert.AreEqual(default, tooLarge.Envelope);
        Assert.IsFalse(tooLarge.Envelope.IsValid);

        Parsed empty = await ParserKit.ParseAsync(parser, [], entry);
        Assert.AreEqual(RpcParseStatus.PayloadEmpty, empty.Returned);
        Assert.AreEqual(new RpcParseError(RpcParseStatus.PayloadEmpty, 0, -1), empty.Error);
        Assert.IsFalse(empty.Envelope.IsValid);
    }

    [TestMethod]
    [DynamicData(nameof(Entries))]
    public async Task ExchangeIdZero_IsAllocated_AndOthersAreKept(Entry entry)
    {
        RpcParser parser = ParserKit.Parser();
        byte[] payload = ParserKit.Utf8("""{"jsonrpc":"2.0","id":1,"method":"a"}""");
        RpcParseContext unset = ParserKit.Context with { ExchangeId = 0 };
        using Parsed first = await ParserKit.ParseAsync(parser, payload, entry, unset);
        using Parsed second = await ParserKit.ParseAsync(parser, payload, entry, unset);
        Assert.IsGreaterThan(0L, first.Envelope.ExchangeId);
        Assert.IsGreaterThan(first.Envelope.ExchangeId, second.Envelope.ExchangeId, "NextExchangeId is monotonic");
        long next = RpcEventHub.NextExchangeId();
        Assert.IsGreaterThan(second.Envelope.ExchangeId, next, "the parser drew from RpcEventHub.NextExchangeId");

        using Parsed kept = await ParserKit.ParseAsync(parser, payload, entry, ParserKit.Context with { ExchangeId = -5 });
        Assert.AreEqual(-5L, kept.Envelope.ExchangeId);
    }

    [TestMethod]
    public void MultiSegmentSequence_MatchesTheSpan()
    {
        RpcParser parser = ParserKit.Parser(ParserKit.Compatible);
        byte[] payload = ParserKit.Utf8(Batch);
        ReadOnlySequence<byte> sequence = ParserKit.Segmented(payload, 1);
        Assert.IsFalse(sequence.IsSingleSegment);
        RpcParseStatus status = parser.TryParseRequest(in sequence, ParserKit.Context, out RpcEnvelope envelope, out RpcParseError error);
        using var p = new Parsed(status, envelope, error, payload);
        Assert.AreEqual(Fingerprint(ParserKit.Parse(Batch, ParserKit.Compatible)), Fingerprint(p));
    }

    [TestMethod]
    public async Task StreamArguments_AreCallerErrors()
    {
        RpcParser parser = ParserKit.Parser();
#pragma warning disable CA2012 // Both calls throw before a ValueTask exists.
        Assert.ThrowsExactly<ArgumentNullException>(() => { _ = parser.ParseRequestAsync(null!, null, ParserKit.Context, CancellationToken.None); });
        Assert.ThrowsExactly<ArgumentOutOfRangeException>(() => { _ = parser.ParseRequestAsync(new MemoryStream(), -1, ParserKit.Context, CancellationToken.None); });
#pragma warning restore CA2012

        using var cancelled = new CancellationTokenSource();
        await cancelled.CancelAsync();
        await Assert.ThrowsAsync<OperationCanceledException>(
            async () => await parser.ParseRequestAsync(new ScriptedStream([1]), null, ParserKit.Context, cancelled.Token));
    }

    [TestMethod]
    public async Task StreamThatYields_ParsesABatchOfOneHundred()
    {
        RpcParser parser = ParserKit.Parser();
        byte[] payload = ParserKit.Utf8(ParserKit.Batch(100));
        var stream = new ScriptedStream(payload, chunk: 512, yieldEachRead: true);
        RpcParseResult result = await parser.ParseRequestAsync(stream, payload.Length, ParserKit.Context, CancellationToken.None).AsTask().WaitAsync(IngestTestKit.HangTimeout);
        using var p = new Parsed(result.Status, result.Envelope, result.Error, payload);
        Assert.AreEqual(RpcParseStatus.Success, p.Returned);
        Assert.AreEqual(100, p.Count);
        Assert.AreEqual("100", p.Id(99));
    }

    // Review finding: the walk's PayloadEmpty (a whitespace-only or BOM-only body) came with a valid envelope, against
    // the contract that PayloadEmpty, like every ingest failure, comes with a default one.
    [TestMethod]
    [DynamicData(nameof(Entries))]
    public async Task WhitespaceOrBomOnlyBody_IsPayloadEmpty_WithADefaultEnvelope(Entry entry)
    {
        byte[][] bodies = [ParserKit.Utf8(" \r\n\t"), [0xEF, 0xBB, 0xBF], [0xEF, 0xBB, 0xBF, 0x20, 0x0A]];
        foreach (byte[] body in bodies)
        {
            RpcBufferPool pool = EnvelopeTestKit.NewPool();
            var sink = new ParseEventSink();
            RpcParser parser = ParserKit.Parser(ParserKit.Compatible, pool, ParseEventSink.Hub(sink));
            Parsed p = await ParserKit.ParseAsync(parser, body, entry);
            string context = $"{entry}, {body.Length} bytes";

            Assert.AreEqual(RpcParseStatus.PayloadEmpty, p.Returned, context);
            Assert.AreEqual(new RpcParseError(RpcParseStatus.PayloadEmpty, 0, -1), p.Error, context);
            Assert.AreEqual(default, p.Envelope, context);
            Assert.AreEqual(0, pool.OutstandingBytes, $"the payload went back with the state: {context}");
            Assert.AreEqual(1, pool.EnvelopeStates.Count, $"the state is back in the pool: {context}");

            // Events still fire once: the walk ran, so they carry the body's length.
            Assert.AreEqual("1001@-1,1004@-1", string.Join(",", sink.Events.Select(e => $"{e.Id.Value}@{e.MessageIndex}")), context);
            Assert.IsTrue(sink.Events.All(e => e.Status == (int)RpcParseStatus.PayloadEmpty && e.Bytes == body.Length), context);

            // The rejection writer takes the status separately, so the PayloadEmpty golden is unchanged.
            ArrayBufferWriter<byte> output = new();
            Assert.AreEqual(RpcWriteStatus.Success, RpcErrorWriter.TryWriteRejection(p.Envelope, p.Returned, RpcErrorMapping.Default, output, out bool rejected, out int httpStatus), context);
            Assert.IsTrue(rejected, context);
            Assert.AreEqual(400, httpStatus, context);
            Assert.AreEqual("""{"jsonrpc":"2.0","id":null,"error":{"code":-32600,"message":"Invalid Request"}}""", Encoding.UTF8.GetString(output.WrittenSpan), context);
        }
    }

    // Nit: PayloadTooLarge points at the first byte past the limit on every entry point. The one exception is a declared
    // length above the limit, refused before any read, which has no position: 0. Pinned here and in RpcParser's docs.
    [TestMethod]
    public async Task PayloadTooLarge_Offset_IsTheLimit_OnEveryEntryPoint()
    {
        const int Limit = 16;
        RpcParser parser = ParserKit.Parser(ParserKit.WithLimits(ParserKit.Strict, l => l with { MaxPayloadBytes = Limit }));
        byte[] payload = ParserKit.Utf8("""{"jsonrpc":"2.0","id":1,"method":"a"}""");
        var expected = new RpcParseError(RpcParseStatus.PayloadTooLarge, Limit, -1);
        foreach (Entry entry in ParserKit.AllEntries)
        {
            // The stream entries pass no declared length, so the body is read up to the limit and one byte past it.
            Parsed p = await ParserKit.ParseAsync(parser, payload, entry);
            Assert.AreEqual(expected, p.Error, entry.ToString());
        }

        RpcParseResult declaredAtLimit = await parser.ParseRequestAsync(new ScriptedStream(payload, chunk: 7), Limit, ParserKit.Context, CancellationToken.None);
        Assert.AreEqual(expected, declaredAtLimit.Error, "declared length equal to the limit, more bytes sent");

        RpcParseResult declaredOver = await parser.ParseRequestAsync(new ScriptedStream(payload, chunk: 7), payload.Length, ParserKit.Context, CancellationToken.None);
        Assert.AreEqual(new RpcParseError(RpcParseStatus.PayloadTooLarge, 0, -1), declaredOver.Error, "refused before any read");
    }

    // Nit: a stream parse that ends in an exception has no status to report, so it emits no event; an I/O failure is a
    // status (PayloadAborted) and emits 1001 and 1004 as usual (RpcParseEvents remarks).
    [TestMethod]
    public async Task StreamParseEndingInAnException_EmitsNoEvents()
    {
        RpcBufferPool pool = EnvelopeTestKit.NewPool();
        var sink = new ParseEventSink();
        RpcParser parser = ParserKit.Parser(pool: pool, events: ParseEventSink.Hub(sink));

        await Assert.ThrowsExactlyAsync<InvalidOperationException>(
            async () => await parser.ParseRequestAsync(new ThrowingStream(new InvalidOperationException("stream bug")), null, ParserKit.Context, CancellationToken.None));
        Assert.IsEmpty(sink.Events, "a non-I/O stream exception");

        using var cancel = new CancellationTokenSource();
        await Assert.ThrowsAsync<OperationCanceledException>(
            async () => await parser.ParseRequestAsync(new ThrowingStream(null, cancelOnRead: cancel), null, ParserKit.Context, cancel.Token));
        Assert.IsEmpty(sink.Events, "the caller's cancellation mid-read");

        RpcParseResult aborted = await parser.ParseRequestAsync(new ThrowingStream(new IOException("client abort")), null, ParserKit.Context, CancellationToken.None);
        Assert.AreEqual(RpcParseStatus.PayloadAborted, aborted.Status);
        Assert.AreEqual("1001@-1,1004@-1", string.Join(",", sink.Events.Select(e => $"{e.Id.Value}@{e.MessageIndex}")), "an I/O failure is a status");
        Assert.AreEqual(0, pool.OutstandingBytes);
    }

    /// <summary>A body stream whose reads throw <paramref name="failure"/>, or cancel <paramref name="cancelOnRead"/> and return one byte.</summary>
    private sealed class ThrowingStream(Exception? failure, CancellationTokenSource? cancelOnRead = null) : Stream
    {
        public override bool CanRead => true;

        public override bool CanSeek => false;

        public override bool CanWrite => false;

        public override long Length => throw new NotSupportedException();

        public override long Position
        {
            get => throw new NotSupportedException();
            set => throw new NotSupportedException();
        }

        public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            if (cancelOnRead is not null)
            {
                cancelOnRead.Cancel();
                buffer.Span[0] = (byte)'{';
                return ValueTask.FromResult(1);
            }

            return ValueTask.FromException<int>(failure!);
        }

        public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();

        public override void Flush()
        {
        }

        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();

        public override void SetLength(long value) => throw new NotSupportedException();

        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }

    private static string Fingerprint(Parsed p)
    {
        var text = new StringBuilder();
        text.Append(p.Status).Append('|').Append(p.Error).Append('|').Append(p.Count);
        for (int i = 0; i < p.Count; i++)
        {
            RpcMessage m = p[i];
            text.Append('|').Append(m.Status).Append(',').Append(m.Kind).Append(',').Append(m.Flags).Append(',')
                .Append(m.Range.Offset).Append(',').Append(m.Range.Length).Append(',').Append(p.Id(i)).Append(',').Append(p.Method(i))
                .Append(',').Append(p.Envelope.GetMessageError(i));
        }

        return text.ToString();
    }
}
