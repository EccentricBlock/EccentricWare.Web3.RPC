using System.Buffers;
using System.Runtime.InteropServices;
using EccentricWare.Web3.RPC.Buffers;
using EccentricWare.Web3.RPC.Diagnostics;
using EccentricWare.Web3.RPC.Fields;
using EccentricWare.Web3.RPC.Methods;
using EccentricWare.Web3.RPC.Parsing;

namespace EccentricWare.Web3.RPC.FuzzTests;

/// <summary>
/// Fuzzes <see cref="RpcParser"/>'s request entry points with the input as the payload (spec §17.5), under each profile
/// with the <see cref="RpcDialect.Unknown"/> and <see cref="RpcDialect.Geth"/> dialects, plus one configuration with tight
/// limits and one with a 1 KiB pool budget, so small inputs reach the limit and refusal paths.
/// </summary>
/// <remarks>
/// Properties, each a crash when violated:
/// <list type="bullet">
/// <item>no exception crosses the API (G5): an exception from a parse or an envelope read reaches SharpFuzz, and a
/// first-chance exception on the fuzzing thread during a parse call is a finding even when the library catches it;</item>
/// <item>the return value is <c>error.Status</c>; a default envelope comes only with an ingest status;</item>
/// <item>every range the envelope exposes (message, value, id, method, field) lies inside the unified space (§5.2): it
/// resolves through <see cref="RpcEnvelope.Slice"/> to exactly its length, and a range that starts in the payload ends
/// there; payload bytes equal the input;</item>
/// <item>error offsets lie inside the payload (ingest failures included), and the error's message index inside the envelope;</item>
/// <item>results are deterministic: a second span parse, a borrowed parse and a three-segment sequence parse give the
/// same fingerprint (statuses, offsets, ranges, flags, kinds, classification, fields and the id, method and field
/// bytes); under a pool budget, two borrowed parses are compared with each other instead;</item>
/// <item>reads after <see cref="RpcEnvelope.Dispose"/>, and reads of a default envelope, throw
/// <see cref="ObjectDisposedException"/>;</item>
/// <item>the pool's <see cref="RpcBufferPool.OutstandingBytes"/> is back at its starting value after each dispose.</item>
/// </list>
/// </remarks>
internal static class RequestParserTarget
{
    private static readonly RpcParseContext Context = new(RpcProtocol.Evm, RpcTransportKind.Http, ExchangeId: 1, ConnectionId: 1);

    // Shared by every configuration but the budgeted one. The target runs on one thread, so OutstandingBytes moves
    // only with its own parses.
    private static readonly RpcBufferPool SharedPool = new();

    private static readonly Configuration[] Configurations = CreateConfigurations();

    private static readonly List<long> Reference = [];
    private static readonly List<long> Candidate = [];
    private static readonly List<long> BorrowedReference = [];

    // The input as an array, for the borrowed and sequence entry points.
    private static byte[] _payload = new byte[4096];

    // G5 also forbids internal exception paths driven by input, so any first-chance exception on the fuzzing thread
    // during a parse call is a finding, even if the library catches it.
    private static bool _subscribed;
    private static int _fuzzThread;
    private static bool _parsing;
    private static Exception? _internalException;

    private enum Entry
    {
        Span,
        Borrowed,
        Segments,
    }

    // Each probe of a disposed envelope costs an exception, so the full set runs once per input.
    private enum DisposeProbe
    {
        None,
        Status,
        Full,
    }

    public static void Run(ReadOnlySpan<byte> input)
    {
        if (!_subscribed)
        {
            _fuzzThread = Environment.CurrentManagedThreadId;
            AppDomain.CurrentDomain.FirstChanceException += (_, e) =>
            {
                if (_parsing && Environment.CurrentManagedThreadId == _fuzzThread)
                {
                    _internalException ??= e.Exception;
                }
            };
            _subscribed = true;
        }

        if (_payload.Length < input.Length)
        {
            _payload = new byte[Math.Max(input.Length, _payload.Length * 2)];
        }

        input.CopyTo(_payload);
        ReadOnlyMemory<byte> payload = _payload.AsMemory(0, input.Length);
        ReadOnlySequence<byte> segments = Segments(payload);

        DisposeProbe probe = DisposeProbe.Full;
        foreach (Configuration configuration in Configurations)
        {
            Reference.Clear();
            ParseAndCheck(configuration, payload, segments, Entry.Span, Reference, probe);
            probe = DisposeProbe.Status;

            foreach (Entry entry in (ReadOnlySpan<Entry>)[Entry.Span, Entry.Borrowed, Entry.Segments])
            {
                // A borrowed parse rents no payload copy, so a pool budget can refuse the copying entries alone. Under
                // a budget, borrowed parses are compared with each other instead.
                List<long> expected = Reference;
                if (entry == Entry.Borrowed && configuration.Budgeted)
                {
                    BorrowedReference.Clear();
                    ParseAndCheck(configuration, payload, segments, entry, BorrowedReference, DisposeProbe.None);
                    expected = BorrowedReference;
                }

                Candidate.Clear();
                ParseAndCheck(configuration, payload, segments, entry, Candidate, DisposeProbe.None);
                FuzzPropertyException.Check(
                    CollectionsMarshal.AsSpan(expected).SequenceEqual(CollectionsMarshal.AsSpan(Candidate)),
                    $"{configuration.Name}: the {entry} parse ({(RpcParseStatus)Candidate[0]}) differs from the reference parse ({(RpcParseStatus)expected[0]}).");
            }
        }
    }

    private static void ParseAndCheck(Configuration configuration, ReadOnlyMemory<byte> payload, in ReadOnlySequence<byte> segments, Entry entry, List<long> fingerprint, DisposeProbe probe)
    {
        string name = $"{configuration.Name}/{entry}";
        RpcBufferPool pool = configuration.Pool;
        long outstandingBefore = pool.OutstandingBytes;
        RpcParser parser = configuration.Parser;
        RpcEnvelope envelope;
        RpcParseError error;
        RpcParseStatus returned;
        _internalException = null;
        _parsing = true;
        try
        {
            returned = entry switch
            {
                Entry.Span => parser.TryParseRequest(payload.Span, in Context, out envelope, out error),
                Entry.Borrowed => parser.TryParseRequestBorrowed(payload, in Context, out envelope, out error),
                _ => parser.TryParseRequest(in segments, in Context, out envelope, out error),
            };
        }
        finally
        {
            _parsing = false;
        }

        if (_internalException is not null)
        {
            envelope.Dispose();
            throw new FuzzPropertyException($"{name}: the parse raised an internal {_internalException.GetType().Name} (G5).", _internalException);
        }

        FuzzPropertyException.Check(returned == error.Status, $"{name}: returned {returned}, error.Status is {error.Status}.");
        fingerprint.Add((long)error.Status);
        fingerprint.Add(error.Offset);
        fingerprint.Add(error.MessageIndex);

        if (!envelope.IsValid)
        {
            FuzzPropertyException.Check(
                error.Status is >= RpcParseStatus.PayloadEmpty and <= RpcParseStatus.PayloadAborted && error.MessageIndex == -1,
                $"{name}: a default envelope with {error.Status}, message index {error.MessageIndex}.");
            FuzzPropertyException.Check(error.Offset >= 0 && error.Offset <= payload.Length, $"{name}: ingest error offset {error.Offset} for {payload.Length} input bytes.");
            CheckReadsThrow(envelope, name, probe);
            FuzzPropertyException.Check(pool.OutstandingBytes == outstandingBefore, $"{name}: ingest failure left {pool.OutstandingBytes - outstandingBefore} bytes outstanding.");
            return;
        }

        RpcEnvelope disposed = envelope;
        try
        {
            CheckEnvelope(configuration, payload.Span, envelope, error, fingerprint, name, entry == Entry.Borrowed);
        }
        finally
        {
            envelope.Dispose();
        }

        FuzzPropertyException.Check(!disposed.IsValid, $"{name}: IsValid after dispose.");
        CheckReadsThrow(disposed, name, probe);
        FuzzPropertyException.Check(pool.OutstandingBytes == outstandingBefore, $"{name}: dispose left {pool.OutstandingBytes - outstandingBefore} bytes outstanding.");
    }

    private static void CheckEnvelope(Configuration configuration, ReadOnlySpan<byte> input, RpcEnvelope envelope, RpcParseError error, List<long> fingerprint, string name, bool borrowed)
    {
        FuzzPropertyException.Check(envelope.Status == error.Status, $"{name}: envelope status {envelope.Status}, error status {error.Status}.");
        RpcEnvelopeFlags flags = envelope.Flags;
        FuzzPropertyException.Check(((flags & RpcEnvelopeFlags.Borrowed) != 0) == borrowed, $"{name}: Borrowed flag is wrong.");
        fingerprint.Add((long)(flags & ~RpcEnvelopeFlags.Borrowed));

        int payloadLength = envelope.PayloadLength;
        long spaceEnd = (long)payloadLength + configuration.MaxArenaBytes;
        FuzzPropertyException.Check(payloadLength == input.Length, $"{name}: PayloadLength {payloadLength} for {input.Length} input bytes.");
        FuzzPropertyException.Check(envelope.Slice(new JsonRange(0, payloadLength)).SequenceEqual(input), $"{name}: payload bytes differ from the input.");

        int count = envelope.Count;
        bool isBatch = envelope.IsBatch;
        FuzzPropertyException.Check(count >= 0 && count <= configuration.MaxBatchItems && (isBatch || count <= 1), $"{name}: {count} messages, batch {isBatch}.");
        FuzzPropertyException.Check(error.Offset >= 0 && error.Offset <= payloadLength, $"{name}: error offset {error.Offset} outside a {payloadLength}-byte payload.");
        FuzzPropertyException.Check(error.MessageIndex >= -1 && error.MessageIndex < count, $"{name}: error message index {error.MessageIndex} with {count} messages.");
        fingerprint.Add(isBatch ? 1 : 0);
        fingerprint.Add(count);

        for (int i = 0; i < count; i++)
        {
            RpcMessage message = envelope[i];
            string at = $"{name} message {i}";
            CheckInPayload(envelope, message.Range, payloadLength, spaceEnd, $"{at} Range");
            CheckInPayload(envelope, message.ValueRange, payloadLength, spaceEnd, $"{at} ValueRange");
            CheckInPayload(envelope, message.IdRange, payloadLength, spaceEnd, $"{at} IdRange");
            CheckInUnifiedSpace(envelope, message.MethodRange, payloadLength, spaceEnd, $"{at} MethodRange");
            if (message.Status == RpcMessageStatus.Success)
            {
                CheckWithin(message.ValueRange, message.Range, $"{at} ValueRange");
                CheckWithin(message.IdRange, message.Range, $"{at} IdRange");
                if (message.MethodRange.Offset < payloadLength)
                {
                    CheckWithin(message.MethodRange, message.Range, $"{at} MethodRange");
                }
            }
            else
            {
                // §20 DR17: a failed message exposes no method and no params, whatever decoy it carried.
                FuzzPropertyException.Check(
                    message.MethodRange.IsEmpty && message.ValueRange.IsEmpty && message.ValueKind == RpcValueKind.None
                        && message.ParamsShape == RpcParamsShape.Absent && message.MethodId == RpcMethodId.None
                        && message.FieldCount == 0 && envelope.GetMethodName(i).IsEmpty && !envelope.TryGetParam(i, 0, out _),
                    $"{at}: failed message ({message.Status}) exposes a method or params.");
            }

            (RpcMessageStatus status, int offset) = envelope.GetMessageError(i);
            FuzzPropertyException.Check(status == message.Status, $"{at}: GetMessageError status {status}, message status {message.Status}.");
            FuzzPropertyException.Check(offset >= -1 && offset < payloadLength, $"{at}: error offset {offset} outside a {payloadLength}-byte payload.");

            ReadOnlySpan<byte> id = envelope.GetIdToken(i);
            ReadOnlySpan<byte> method = envelope.GetMethodName(i);
            FuzzPropertyException.Check(id.Length == message.IdRange.Length && method.Length == message.MethodRange.Length, $"{at}: id or method span length differs from its range.");
            bool integerId = envelope.TryGetIdInt64(i, out long idValue);

            ReadOnlySpan<RpcField> fields = envelope.GetFields(i);
            FuzzPropertyException.Check(fields.Length == message.FieldCount, $"{at}: {fields.Length} fields, FieldCount {message.FieldCount}.");

            fingerprint.Add((long)status);
            fingerprint.Add(offset);
            fingerprint.Add((long)message.Flags);
            fingerprint.Add(((long)message.Kind << 32) | ((long)message.IdKind << 24) | ((long)message.ValueKind << 16) | ((long)message.ParamsShape << 8));
            fingerprint.Add(message.MethodId.Value);
            fingerprint.Add((long)message.FieldPresence);
            fingerprint.Add(message.ErrorCode);
            fingerprint.Add(((long)message.MethodFlags << 32) | ((long)message.Intent << 16) | ((long)message.Cost << 8) | (long)message.RiskLevel);
            AddRange(fingerprint, message.Range);
            AddRange(fingerprint, message.ValueRange);
            AddRange(fingerprint, message.IdRange);
            AddRange(fingerprint, message.MethodRange);
            AddBytes(fingerprint, id);
            AddBytes(fingerprint, method);
            fingerprint.Add(integerId ? idValue : long.MinValue);
            fingerprint.Add(fields.Length);
            foreach (RpcField field in fields)
            {
                CheckInUnifiedSpace(envelope, field.Range, payloadLength, spaceEnd, $"{at} field {field.Id.Value}");
                fingerprint.Add(field.Id.Value);
                fingerprint.Add((long)field.Flags);
                fingerprint.Add(((long)field.ParamIndex << 32) | ((long)field.TokenKind << 16) | field.FactIndex);
                AddRange(fingerprint, field.Range);
                AddBytes(fingerprint, envelope.Slice(field.Range));
            }
        }
    }

    // Ids, message objects and values are raw tokens, so they never point into the arena.
    private static void CheckInPayload(RpcEnvelope envelope, JsonRange range, int payloadLength, long spaceEnd, string what)
    {
        FuzzPropertyException.Check(range.Offset >= 0 && range.Length >= 0 && (long)range.Offset + range.Length <= payloadLength, $"{what} ({range.Offset}, {range.Length}) is outside the {payloadLength}-byte payload.");
        CheckInUnifiedSpace(envelope, range, payloadLength, spaceEnd, what);
    }

    // spaceEnd is PayloadLength + MaxArenaBytes. Slice accepts any empty range, so the bound is what keeps an empty
    // range's offset honest.
    private static void CheckInUnifiedSpace(RpcEnvelope envelope, JsonRange range, int payloadLength, long spaceEnd, string what)
    {
        FuzzPropertyException.Check(range.Offset >= 0 && range.Length >= 0, $"{what} ({range.Offset}, {range.Length}) is negative.");
        FuzzPropertyException.Check((long)range.Offset + range.Length <= spaceEnd, $"{what} ({range.Offset}, {range.Length}) ends past the unified space ({spaceEnd}).");
        FuzzPropertyException.Check(
            range.Offset >= payloadLength || (long)range.Offset + range.Length <= payloadLength,
            $"{what} ({range.Offset}, {range.Length}) straddles the end of the {payloadLength}-byte payload.");

        // Slice throws ArgumentOutOfRangeException unless the range lies in the payload or in one arena chunk's used bytes.
        int resolved = envelope.Slice(range).Length;
        FuzzPropertyException.Check(resolved == range.Length, $"{what} ({range.Offset}, {range.Length}) resolved to {resolved} bytes.");
    }

    private static void CheckWithin(JsonRange inner, JsonRange outer, string what)
    {
        FuzzPropertyException.Check(
            inner.IsEmpty || (inner.Offset >= outer.Offset && (long)inner.Offset + inner.Length <= (long)outer.Offset + outer.Length),
            $"{what} ({inner.Offset}, {inner.Length}) is outside its message ({outer.Offset}, {outer.Length}).");
    }

    // A default or disposed envelope: every data member throws ObjectDisposedException (§5.3).
    private static void CheckReadsThrow(RpcEnvelope envelope, string name, DisposeProbe probe)
    {
        if (probe == DisposeProbe.None)
        {
            return;
        }

        FuzzPropertyException.CheckThrowsDisposed(() => _ = envelope.Status, $"{name}: Status");
        if (probe != DisposeProbe.Full)
        {
            return;
        }

        FuzzPropertyException.CheckThrowsDisposed(() => _ = envelope.Count, $"{name}: Count");
        FuzzPropertyException.CheckThrowsDisposed(() => _ = envelope.Flags, $"{name}: Flags");
        FuzzPropertyException.CheckThrowsDisposed(() => _ = envelope.PayloadLength, $"{name}: PayloadLength");
        FuzzPropertyException.CheckThrowsDisposed(() => _ = envelope[0], $"{name}: this[0]");
        FuzzPropertyException.CheckThrowsDisposed(() => _ = envelope.GetRef(0).Status, $"{name}: GetRef");
        FuzzPropertyException.CheckThrowsDisposed(() => _ = envelope.GetMessageError(0), $"{name}: GetMessageError");
        FuzzPropertyException.CheckThrowsDisposed(() => _ = envelope.GetFields(0).Length, $"{name}: GetFields");
        FuzzPropertyException.CheckThrowsDisposed(() => _ = envelope.GetMethodName(0).Length, $"{name}: GetMethodName");
        FuzzPropertyException.CheckThrowsDisposed(() => _ = envelope.GetIdToken(0).Length, $"{name}: GetIdToken");
        FuzzPropertyException.CheckThrowsDisposed(() => _ = envelope.TryGetIdInt64(0, out _), $"{name}: TryGetIdInt64");
        FuzzPropertyException.CheckThrowsDisposed(() => _ = envelope.TryGetField(0, default, out _), $"{name}: TryGetField");
        FuzzPropertyException.CheckThrowsDisposed(() => _ = envelope.TryGetParam(0, 0, out _), $"{name}: TryGetParam");
        FuzzPropertyException.CheckThrowsDisposed(() => _ = envelope.Slice(new JsonRange(0, 0)).Length, $"{name}: Slice");
        FuzzPropertyException.CheckThrowsDisposed(() => _ = envelope.CopyTo(new JsonRange(0, 0), new ArrayBufferWriter<byte>()), $"{name}: CopyTo");
    }

    private static void AddRange(List<long> fingerprint, JsonRange range) => fingerprint.Add(((long)range.Offset << 32) | (uint)range.Length);

    private static void AddBytes(List<long> fingerprint, ReadOnlySpan<byte> bytes)
    {
        fingerprint.Add(bytes.Length);
        foreach (byte b in bytes)
        {
            fingerprint.Add(b);
        }
    }

    // Three segments at a third and two thirds, so tokens straddle segment boundaries.
    private static ReadOnlySequence<byte> Segments(ReadOnlyMemory<byte> payload)
    {
        int first = payload.Length / 3;
        int second = 2 * payload.Length / 3;
        var head = new Segment(payload[..first], 0);
        Segment middle = head.Append(payload[first..second]);
        Segment tail = middle.Append(payload[second..]);
        return new ReadOnlySequence<byte>(head, 0, tail, tail.Memory.Length);
    }

    private static Configuration[] CreateConfigurations()
    {
        RpcMethodRegistry registry = new RpcMethodRegistryBuilder().Build();
        RpcEventHub.Builder events = new RpcEventHub.Builder().AddSink(new ReadingSink()).SetRateLimit(0).IncludeUnlistedMethodNames(true);
        List<Configuration> configurations = [];
        foreach ((string profileName, RpcProfile profile) in (ReadOnlySpan<(string, RpcProfile)>)[("Strict", RpcProfile.Strict), ("Compatible", RpcProfile.Compatible), ("Permissive", RpcProfile.Permissive)])
        {
            foreach (RpcDialect dialect in (ReadOnlySpan<RpcDialect>)[RpcDialect.Unknown, RpcDialect.Geth])
            {
                configurations.Add(Configuration.Create($"{profileName}/{dialect}", RpcParserOptions.Default with { Profile = profile, Dialect = dialect }, SharedPool, registry, events));
            }
        }

        RpcParserOptions tight = RpcParserOptions.Default with
        {
            Profile = RpcProfile.Compatible,
            Limits = RpcParserLimits.Default with
            {
                MaxPayloadBytes = 2048,
                MaxArenaBytes = 64,
                MaxBatchItems = 3,
                MaxIdBytes = 6,
                MaxMethodBytes = 8,
                MaxKeyBytes = 16,
                MaxMembersPerObject = 4,
                MaxDepth = 5,
                MaxParams = 2,
            },
        };
        configurations.Add(Configuration.Create("Compatible/TightLimits", tight, SharedPool, registry, events));

        // A 1 KiB budget refuses rents for larger inputs, so the ResourceExhausted paths and their accounting run too.
        configurations.Add(Configuration.Create("Strict/TightBudget", RpcParserOptions.Default, new RpcBufferPool(maxOutstandingBytes: 1024), registry, events));
        return [.. configurations];
    }

    private sealed record Configuration(string Name, RpcParser Parser, RpcBufferPool Pool, int MaxBatchItems, int MaxArenaBytes)
    {
        public bool Budgeted => Pool.MaxOutstandingBytes != long.MaxValue;

        public static Configuration Create(string name, RpcParserOptions request, RpcBufferPool pool, RpcMethodRegistry registry, RpcEventHub.Builder events)
        {
            bool built = new RpcOptions.Builder()
                .UsePool(pool)
                .UseRequest(request)
                .UseEvents(events)
                .TryBuild(out RpcOptions? options, out IReadOnlyList<string> errors);
            return built
                ? new Configuration(name, new RpcParser(options!, registry), pool, request.Limits.MaxBatchItems, request.Limits.MaxArenaBytes)
                : throw new InvalidOperationException($"{name}: {string.Join(" ", errors)}");
        }
    }

    // Enables every event and reads its variable-length parts, so the event paths run on fuzzed input too.
    private sealed class ReadingSink : IRpcEventSink
    {
        public long Bytes { get; private set; }

        public bool IsEnabled(RpcEventLevel level, RpcEventCategory category) => true;

        public void OnEvent(in RpcEvent e) => Bytes += e.MethodName.Length + e.Bytes + e.Count;
    }

    private sealed class Segment : ReadOnlySequenceSegment<byte>
    {
        public Segment(ReadOnlyMemory<byte> memory, long runningIndex)
        {
            Memory = memory;
            RunningIndex = runningIndex;
        }

        public Segment Append(ReadOnlyMemory<byte> memory)
        {
            var next = new Segment(memory, RunningIndex + Memory.Length);
            Next = next;
            return next;
        }
    }
}
