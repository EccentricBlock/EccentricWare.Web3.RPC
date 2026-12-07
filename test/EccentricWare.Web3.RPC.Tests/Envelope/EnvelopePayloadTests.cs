using System.Buffers;
using EccentricWare.Web3.RPC.Buffers;
using EccentricWare.Web3.RPC.Parsing;
using EccentricWare.Web3.RPC.Tests.Ingest;
using EccentricWare.Web3.RPC.Tests.Parser;

namespace EccentricWare.Web3.RPC.Tests.Envelope;

/// <summary>
/// <see cref="RpcEnvelope.GetPayload"/>: the received bytes on every entry point, exactly <see cref="RpcEnvelope.PayloadLength"/>
/// long, whatever the parse outcome; the caller's memory for borrowed parses and a pooled copy otherwise; and the
/// generation checks of §5.3.
/// </summary>
[TestClass]
public sealed class EnvelopePayloadTests
{
    private const string Single = """{"jsonrpc":"2.0","id":1,"method":"eth_blockNumber","params":[]}""";

    // A Strict batch with a failed item (InvalidItem): the envelope is valid and the bytes are still the payload's.
    private const string BatchWithFailedItem = """[{"jsonrpc":"2.0","id":1,"method":"eth_chainId"} , {"jsonrpc":"2.0","id":2,"method":"a","method":"b"}]""";

    public static IEnumerable<object[]> Entries => ParserKit.AllEntries.Select(e => new object[] { e });

    [TestMethod]
    [DynamicData(nameof(Entries))]
    public void EveryEntryPoint_ReturnsTheReceivedBytes(Entry entry)
    {
        foreach (string json in new[] { Single, BatchWithFailedItem, """{"jsonrpc":"2.0","id":1,"method":""" })
        {
            byte[] payload = ParserKit.Utf8(json);
            using Parsed parsed = ParserKit.Parse(ParserKit.Parser(), payload, entry);
            ReadOnlySpan<byte> bytes = parsed.Envelope.GetPayload();

            Assert.IsTrue(bytes.SequenceEqual(payload), $"{entry}: {json}");
            Assert.AreEqual(parsed.Envelope.PayloadLength, bytes.Length);
            Assert.AreEqual(entry == Entry.Borrowed, bytes.Overlaps(payload), $"{entry}: only a borrowed parse reads the caller's array in place");
        }
    }

    [TestMethod]
    [DynamicData(nameof(Entries))]
    public void MessageRanges_LieInsideThePayload(Entry entry)
    {
        byte[] payload = ParserKit.Utf8(BatchWithFailedItem);
        using Parsed parsed = ParserKit.Parse(ParserKit.Parser(), payload, entry);
        ReadOnlySpan<byte> bytes = parsed.Envelope.GetPayload();

        Assert.AreEqual(RpcParseStatus.InvalidItem, parsed.Status);
        for (int i = 0; i < parsed.Count; i++)
        {
            JsonRange range = parsed[i].Range;
            Assert.IsTrue(bytes.Slice(range.Offset, range.Length).SequenceEqual(parsed.Envelope.Slice(range)), $"message {i}");
        }
    }

    [TestMethod]
    public void ByteOrderMark_IsPartOfThePayload()
    {
        byte[] payload = [0xEF, 0xBB, 0xBF, .. ParserKit.Utf8(Single)];
        using Parsed strict = ParserKit.Parse(ParserKit.Parser(), payload);
        using Parsed compatible = ParserKit.Parse(ParserKit.Parser(ParserKit.Compatible), payload);

        Assert.AreEqual(RpcParseStatus.BomNotAllowed, strict.Status);
        Assert.IsTrue(strict.Envelope.GetPayload().SequenceEqual(payload));
        Assert.AreEqual(RpcParseStatus.Success, compatible.Status);
        Assert.IsTrue(compatible.Envelope.GetPayload().SequenceEqual(payload));
    }

    [TestMethod]
    public void BorrowedArraySegment_ReturnsOnlyTheSegment()
    {
        byte[] payload = ParserKit.Utf8(Single);
        byte[] surrounded = [.. "garbage"u8, .. payload, .. "trailing"u8];
        ReadOnlyMemory<byte> segment = surrounded.AsMemory(7, payload.Length);
        RpcParser parser = ParserKit.Parser();

        Assert.AreEqual(RpcParseStatus.Success, parser.TryParseRequestBorrowed(segment, ParserKit.Context, out RpcEnvelope envelope, out _));
        using (envelope)
        {
            ReadOnlySpan<byte> bytes = envelope.GetPayload();
            Assert.IsTrue(bytes.SequenceEqual(payload));
            Assert.IsTrue(surrounded.AsSpan().Overlaps(bytes, out int offset) && offset == 7, "the caller's memory, read in place");
        }
    }

    [TestMethod]
    public void BorrowedMemoryWithoutAnArray_ReturnsTheManagersSpan()
    {
        byte[] payload = ParserKit.Utf8(BatchWithFailedItem);
        using NativeMemory memory = new([.. payload]);
        RpcParser parser = ParserKit.Parser();

        parser.TryParseRequestBorrowed(memory.Memory, ParserKit.Context, out RpcEnvelope envelope, out RpcParseError error);
        using (envelope)
        {
            Assert.AreEqual(RpcParseStatus.InvalidItem, error.Status);
            Assert.AreEqual(RpcEnvelopeFlags.Borrowed, envelope.Flags & RpcEnvelopeFlags.Borrowed);
            ReadOnlySpan<byte> bytes = envelope.GetPayload();
            Assert.IsTrue(bytes.SequenceEqual(payload));
            Assert.IsTrue(memory.Contents.AsSpan().Overlaps(bytes, out int offset) && offset == 0, "the manager's memory, read in place");
        }
    }

    [TestMethod]
    public void StreamWithDeclaredLength_ReturnsThePayloadOnly()
    {
        byte[] payload = ParserKit.Utf8(Single);
        RpcParser parser = ParserKit.Parser();
        ScriptedStream stream = new(payload, chunk: 5);

        RpcParseResult result = parser.ParseRequestAsync(stream, payload.Length, ParserKit.Context, CancellationToken.None)
            .AsTask().WaitAsync(IngestTestKit.HangTimeout).GetAwaiter().GetResult();
        using (result.Envelope)
        {
            Assert.IsTrue(result.AllMessagesSucceeded);
            Assert.IsTrue(result.Envelope.GetPayload().SequenceEqual(payload), "pooled buffers are larger; only the payload is returned");
        }
    }

    [TestMethod]
    [DynamicData(nameof(Entries))]
    public void AfterDispose_Throws(Entry entry)
    {
        Parsed parsed = ParserKit.Parse(ParserKit.Parser(), ParserKit.Utf8(Single), entry);
        RpcEnvelope envelope = parsed.Envelope;
        RpcEnvelope copy = envelope;
        parsed.Dispose();

        Assert.ThrowsExactly<ObjectDisposedException>(() => { _ = envelope.GetPayload().Length; });
        Assert.ThrowsExactly<ObjectDisposedException>(() => { _ = copy.GetPayload().Length; }, "copies share the state (§5.3)");
    }

    [TestMethod]
    public void AfterTheStateIsReused_TheOldHandleStillThrows()
    {
        RpcBufferPool pool = EnvelopeTestKit.NewPool(capacity: 1);
        RpcParser parser = ParserKit.Parser(pool: pool);
        Parsed first = ParserKit.Parse(parser, ParserKit.Utf8(Single));
        RpcEnvelope stale = first.Envelope;
        first.Dispose();
        using Parsed second = ParserKit.Parse(parser, ParserKit.Utf8(BatchWithFailedItem));

        Assert.ThrowsExactly<ObjectDisposedException>(() => { _ = stale.GetPayload().Length; }, "a stale handle never reads the next payload");
        Assert.IsTrue(second.Envelope.GetPayload().SequenceEqual(ParserKit.Utf8(BatchWithFailedItem)));
    }

    [TestMethod]
    public void DefaultEnvelope_Throws()
    {
        RpcEnvelope envelope = default;

        Assert.ThrowsExactly<ObjectDisposedException>(() => { _ = envelope.GetPayload().Length; });
    }

    [TestMethod]
    [DataRow("")]
    [DataRow("   ")]
    public void PayloadEmpty_GivesADefaultEnvelope_WhoseAccessorThrows(string json)
    {
        using Parsed parsed = ParserKit.Parse(json);
        RpcEnvelope envelope = parsed.Envelope;

        Assert.AreEqual(RpcParseStatus.PayloadEmpty, parsed.Status);
        Assert.ThrowsExactly<ObjectDisposedException>(() => { _ = envelope.GetPayload().Length; }, "no envelope, so no bytes to forward");
    }

    [TestMethod]
    public void BorrowedMemoryDisposedTooEarly_ThrowsInsteadOfReturningNothing()
    {
        // Rule 9 broken: an empty span here would read as an empty body, so the accessor fails closed.
        NativeMemory memory = new(ParserKit.Utf8(Single));
        ParserKit.Parser().TryParseRequestBorrowed(memory.Memory, ParserKit.Context, out RpcEnvelope envelope, out _);
        using (envelope)
        {
            ((IDisposable)memory).Dispose();

            Assert.IsTrue(envelope.IsValid);
            Assert.ThrowsExactly<InvalidOperationException>(() => { _ = envelope.GetPayload().Length; });
        }
    }

    [TestMethod]
    public void DisposalDuringTheCall_Throws()
    {
        // The memory manager is caller code; if its GetSpan disposes the envelope, the second generation check throws
        // instead of returning bytes from a state that may already serve another payload (§5.3).
        using NativeMemory memory = new(ParserKit.Utf8(Single));
        ParserKit.Parser().TryParseRequestBorrowed(memory.Memory, ParserKit.Context, out RpcEnvelope envelope, out _);
        memory.OnGetSpan = () => envelope.Dispose();

        Assert.ThrowsExactly<ObjectDisposedException>(() => { _ = envelope.GetPayload().Length; });
        Assert.IsFalse(envelope.IsValid);
    }

    /// <summary>Memory whose manager hides its array, so the parser keeps the memory itself (§5.6).</summary>
    private sealed class NativeMemory(byte[] contents) : MemoryManager<byte>
    {
        private byte[]? _contents = contents;

        public byte[] Contents { get; } = contents;

        public Action? OnGetSpan { get; set; }

        public override Span<byte> GetSpan()
        {
            ObjectDisposedException.ThrowIf(_contents is null, this);
            Action? hook = OnGetSpan;
            OnGetSpan = null;
            hook?.Invoke();
            return _contents;
        }

        public override MemoryHandle Pin(int elementIndex = 0) => throw new NotSupportedException();

        public override void Unpin()
        {
        }

        protected override void Dispose(bool disposing) => _contents = null;
    }
}

/// <summary>
/// <see cref="RpcEnvelope.GetPayload"/> allocates nothing, on a live envelope and across warm parse cycles (§5.7).
/// Measured on the current thread; the class runs alone.
/// </summary>
[TestClass]
[DoNotParallelize]
public sealed class EnvelopePayloadAllocationTests
{
    private static readonly byte[] Payload = ParserKit.Utf8("""[{"jsonrpc":"2.0","id":1,"method":"eth_chainId"},{"jsonrpc":"2.0","id":2,"method":"eth_blockNumber"}]""");

    [TestMethod]
    [DataRow(Entry.Span)]
    [DataRow(Entry.Borrowed)]
    public void ParseAndReadThePayload_AllocatesNothingAfterWarmUp(Entry entry)
    {
        RpcBufferPool pool = EnvelopeTestKit.NewPool(smallPool: ArrayPool<byte>.Create(), capacity: 4);
        RpcParser parser = ParserKit.Parser(pool: pool);
        long sum = Cycle(parser, entry, 100);

        long allocated = LeastOfThree(() => sum += Cycle(parser, entry, 5_000));

        Assert.AreEqual(0, allocated);
        Assert.AreEqual(0, pool.OutstandingBytes);
        Assert.IsGreaterThan(0, sum);
    }

    [TestMethod]
    public void RepeatedReadsOfALiveEnvelope_AllocateNothing()
    {
        RpcParser parser = ParserKit.Parser();
        Assert.AreEqual(RpcParseStatus.Success, parser.TryParseRequest(Payload, ParserKit.Context, out RpcEnvelope envelope, out _));
        using (envelope)
        {
            long sum = envelope.GetPayload().Length;
            long allocated = LeastOfThree(() =>
            {
                for (int i = 0; i < 10_000; i++)
                {
                    sum += envelope.GetPayload()[i % Payload.Length];
                }
            });

            Assert.AreEqual(0, allocated);
            Assert.IsGreaterThan(0, sum);
        }
    }

    private static long Cycle(RpcParser parser, Entry entry, int iterations)
    {
        RpcParseContext context = ParserKit.Context;
        long sum = 0;
        for (int i = 0; i < iterations; i++)
        {
            RpcEnvelope envelope;
            if (entry == Entry.Borrowed)
            {
                parser.TryParseRequestBorrowed(Payload, in context, out envelope, out _);
            }
            else
            {
                parser.TryParseRequest(Payload, in context, out envelope, out _);
            }

            sum += envelope.GetPayload().Length;
            envelope.Dispose();
        }

        return sum;
    }

    // The smallest of three runs, as the other allocation tests measure: a one-off runtime allocation on the test thread
    // does not repeat, a steady-state allocation does.
    private static long LeastOfThree(Action action)
    {
        long least = long.MaxValue;
        for (int attempt = 0; attempt < 3 && least != 0; attempt++)
        {
            long before = GC.GetAllocatedBytesForCurrentThread();
            action();
            least = Math.Min(least, GC.GetAllocatedBytesForCurrentThread() - before);
        }

        return least;
    }
}
