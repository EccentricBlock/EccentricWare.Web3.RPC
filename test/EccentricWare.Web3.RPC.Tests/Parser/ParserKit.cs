using System.Buffers;
using System.Text;
using EccentricWare.Web3.RPC.Buffers;
using EccentricWare.Web3.RPC.Diagnostics;
using EccentricWare.Web3.RPC.Ingest;
using EccentricWare.Web3.RPC.Methods;
using EccentricWare.Web3.RPC.Parsing;
using EccentricWare.Web3.RPC.Tests.Ingest;

namespace EccentricWare.Web3.RPC.Tests.Parser;

/// <summary>The four public entry points, plus the sequence and stream variants the tests drive them with.</summary>
public enum Entry
{
    Span,
    Sequence,
    MultiSegmentSequence,
    Borrowed,
    Stream,
    YieldingStream,
}

/// <summary>
/// Builds parsers over test options and runs one payload through any entry point. JSON escapes in test strings are
/// written <c>\\u</c>, so the payload holds a backslash.
/// </summary>
internal static class ParserKit
{
    public static readonly RpcParseContext Context = new(RpcProtocol.Evm, RpcTransportKind.Http, ExchangeId: 77, ConnectionId: 5);

    public static readonly RpcMethodRegistry Registry = new RpcMethodRegistryBuilder().Build();

    public static readonly Entry[] AllEntries = Enum.GetValues<Entry>();

    public static RpcOptions Options(
        RpcParserOptions? request = null,
        RpcBufferPool? pool = null,
        RpcEventHub.Builder? events = null,
        TimeProvider? time = null)
    {
        RpcOptions.Builder builder = new RpcOptions.Builder()
            .UsePool(pool ?? NewPool())
            .UseRequest(request ?? TestProfiles.Strict)
            .UseTimeProvider(time ?? TimeProvider.System);
        if (events is not null)
        {
            builder.UseEvents(events);
        }

        return builder.TryBuild(out RpcOptions? options, out IReadOnlyList<string> errors)
            ? options
            : throw new InvalidOperationException(string.Join(" ", errors));
    }

    public static RpcParser Parser(RpcParserOptions? request = null, RpcBufferPool? pool = null, RpcEventHub.Builder? events = null, TimeProvider? time = null) =>
        new(Options(request, pool, events, time), Registry);

    /// <summary>A batch of <paramref name="count"/> valid requests with ids 1 to <paramref name="count"/>.</summary>
    public static string Batch(int count, Func<int, string>? item = null)
    {
        item ??= i => $$"""{"jsonrpc":"2.0","id":{{i}},"method":"eth_blockNumber"}""";
        return "[" + string.Join(",", Enumerable.Range(1, count).Select(item)) + "]";
    }

    public static Parsed Parse(string json, RpcParserOptions? request = null) => Parse(Parser(request), TestPayloads.Utf8(json));

    public static Parsed Parse(RpcParser parser, byte[] payload, Entry entry = Entry.Span, RpcParseContext? context = null) =>
        ParseAsync(parser, payload, entry, context).GetAwaiter().GetResult();

    public static async Task<Parsed> ParseAsync(RpcParser parser, byte[] payload, Entry entry, RpcParseContext? context = null)
    {
        RpcParseContext ctx = context ?? Context;
        RpcEnvelope envelope;
        RpcParseError error;
        RpcParseStatus returned;
        switch (entry)
        {
            case Entry.Span:
                returned = parser.TryParseRequest(payload, in ctx, out envelope, out error);
                break;
            case Entry.Sequence:
                returned = parser.TryParseRequest(new ReadOnlySequence<byte>(payload), in ctx, out envelope, out error);
                break;
            case Entry.MultiSegmentSequence:
                returned = parser.TryParseRequest(Sequences.Segmented(payload, 3), in ctx, out envelope, out error);
                break;
            case Entry.Borrowed:
                returned = parser.TryParseRequestBorrowed(payload, in ctx, out envelope, out error);
                break;
            default:
                var stream = new ScriptedStream(payload, chunk: 7, yieldEachRead: entry == Entry.YieldingStream);
                RpcParseResult result = await parser.ParseRequestAsync(stream, null, ctx, CancellationToken.None).AsTask().WaitAsync(IngestTestKit.HangTimeout).ConfigureAwait(false);
                return new Parsed(result.Status, result.Envelope, result.Error, payload);
        }

        return new Parsed(returned, envelope, error, payload);
    }
}

/// <summary>One parse: what the entry point returned, the envelope and the error. Dispose returns the state.</summary>
internal sealed class Parsed(RpcParseStatus returned, RpcEnvelope envelope, RpcParseError error, byte[] payload) : IDisposable
{
    public RpcParseStatus Returned { get; } = returned;

    public RpcEnvelope Envelope { get; } = envelope;

    public RpcParseError Error { get; } = error;

    public byte[] Payload { get; } = payload;

    public RpcParseStatus Status => Error.Status;

    public int Count => Envelope.Count;

    public RpcMessage this[int index] => Envelope[index];

    public string Id(int index) => Encoding.UTF8.GetString(Envelope.GetIdToken(index));

    public string Method(int index) => Encoding.UTF8.GetString(Envelope.GetMethodName(index));

    public int OffsetOf(string text, int occurrence = 0) => TestPayloads.OffsetOf(Payload, text, occurrence);

    /// <summary>A payload-level status with no messages (§6.7 single error object, §7.1 no ids).</summary>
    public void AssertSingleErrorObject(RpcParseStatus status, int offset)
    {
        Assert.AreEqual(status, Returned, "the return value is error.Status");
        Assert.AreEqual(status, Error.Status);
        Assert.AreEqual(status, Envelope.Status);
        Assert.AreEqual(offset, Error.Offset, "payload offset");
        Assert.AreEqual(-1, Error.MessageIndex);
        Assert.AreEqual(0, Envelope.Count, "no message, so no id (§7.1)");
    }

    /// <summary>A batch status that keeps every item for per-item framing (§6.7 InvalidItem row, §20 DR2).</summary>
    public void AssertBatchStatus(RpcParseStatus status, int messageIndex, int offset, int count)
    {
        Assert.AreEqual(status, Returned);
        Assert.AreEqual(status, Envelope.Status);
        Assert.IsTrue(Envelope.IsBatch);
        Assert.AreEqual(messageIndex, Error.MessageIndex, "the first item that caused it");
        Assert.AreEqual(offset, Error.Offset);
        Assert.AreEqual(count, Envelope.Count);
    }

    public void Dispose() => Envelope.Dispose();
}

/// <summary>An owned copy of every event field the parser sets.</summary>
internal sealed record ParseEvent(
    RpcEventId Id,
    RpcEventLevel Level,
    RpcEventCategory Category,
    long ExchangeId,
    long ConnectionId,
    int MessageIndex,
    RpcMethodId MethodId,
    string MethodName,
    int Status,
    RpcStatusKind StatusKind,
    int ErrorCode,
    int HttpStatus,
    long Bytes,
    long Count,
    TimeSpan Duration,
    RpcMessageFlags Flags,
    System.Diagnostics.ActivityTraceId TraceId);

/// <summary>Records every event, at every level and category.</summary>
internal sealed class ParseEventSink : IRpcEventSink
{
    private readonly List<ParseEvent> _events = [];

    public IReadOnlyList<ParseEvent> Events
    {
        get
        {
            lock (_events)
            {
                return [.. _events];
            }
        }
    }

    public static RpcEventHub.Builder Hub(ParseEventSink sink, bool includeUnlistedNames = false) =>
        new RpcEventHub.Builder().AddSink(sink).SetRateLimit(0).IncludeUnlistedMethodNames(includeUnlistedNames);

    public void Clear()
    {
        lock (_events)
        {
            _events.Clear();
        }
    }

    public bool IsEnabled(RpcEventLevel level, RpcEventCategory category) => true;

    public void OnEvent(in RpcEvent e)
    {
        var copy = new ParseEvent(
            e.Id, e.Level, e.Category, e.ExchangeId, e.ConnectionId, e.MessageIndex, e.MethodId, Encoding.UTF8.GetString(e.MethodName),
            e.Status, e.StatusKind, e.ErrorCode, e.HttpStatus, e.Bytes, e.Count, e.Duration, e.Flags, e.TraceId);
        lock (_events)
        {
            _events.Add(copy);
        }
    }
}
