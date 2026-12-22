using System.Buffers;
using System.Diagnostics;
using System.Globalization;
using System.Text.Unicode;
using EccentricWare.Web3.RPC.Methods;

namespace EccentricWare.Web3.RPC.Diagnostics;

/// <summary>
/// One structured event (§13.2). It is a <see langword="ref struct"/>, so delivering it allocates nothing; spans in it are
/// valid only during <see cref="IRpcEventSink.OnEvent"/>. Consumers build their own events with the constructor and
/// <see langword="init"/> properties, then pass them to <see cref="RpcEventHub.Emit"/>.
/// </summary>
public readonly ref struct RpcEvent
{
    /// <summary>Creates an event. <see cref="MessageIndex"/> starts at -1 (not message-specific).</summary>
    /// <param name="id">The event id.</param>
    /// <param name="level">The level.</param>
    /// <param name="category">The category.</param>
    public RpcEvent(RpcEventId id, RpcEventLevel level, RpcEventCategory category)
    {
        Id = id;
        Level = level;
        Category = category;
        MessageIndex = -1;
    }

    /// <summary>The stable numeric id (§13.4).</summary>
    public RpcEventId Id { get; }

    /// <summary>The level. Values match <c>Microsoft.Extensions.Logging.LogLevel</c>.</summary>
    public RpcEventLevel Level { get; }

    /// <summary>The category.</summary>
    public RpcEventCategory Category { get; }

    /// <summary>When the event happened. The hub fills it from its <see cref="TimeProvider"/> when left at its default.</summary>
    public DateTimeOffset Timestamp { get; init; }

    /// <summary>The exchange the event belongs to (<see cref="RpcEventHub.NextExchangeId"/>), or 0.</summary>
    public long ExchangeId { get; init; }

    /// <summary>The WebSocket connection id, or 0 when the event is not about a WebSocket.</summary>
    public long ConnectionId { get; init; }

    /// <summary>The message index within the payload, or -1 when the event is not message-specific.</summary>
    public int MessageIndex { get; init; }

    /// <summary>The registry's method id, or <see cref="RpcMethodId.None"/> for an unlisted method.</summary>
    public RpcMethodId MethodId { get; init; }

    /// <summary>
    /// The UTF-8 method name. The hub delivers it only for registered methods. For an unlisted method
    /// (<see cref="MethodId"/> is <see cref="RpcMethodId.None"/>) it delivers an empty span, or, when
    /// <see cref="RpcEventHub.IncludeUnlistedMethodNames"/> is on, an escaped copy of at most 64 bytes (§13.5). Library
    /// emitters set a non-default <see cref="MethodId"/> only with the registry's canonical name, never with input bytes.
    /// </summary>
    public ReadOnlySpan<byte> MethodName { get; init; }

    /// <summary>The status value; <see cref="StatusKind"/> names its enum.</summary>
    public int Status { get; init; }

    /// <summary>The enum that <see cref="Status"/> belongs to.</summary>
    public RpcStatusKind StatusKind { get; init; }

    /// <summary>A JSON-RPC error code, or 0.</summary>
    public int ErrorCode { get; init; }

    /// <summary>An HTTP status code, or 0.</summary>
    public int HttpStatus { get; init; }

    /// <summary>A byte count, or 0.</summary>
    public long Bytes { get; init; }

    /// <summary>
    /// A count, or 0: the message count of <see cref="RpcEventId.PayloadParsed"/>, the suppressed count of
    /// <see cref="RpcEventId.EventsSuppressed"/>, or the faults since the last report of <see cref="RpcEventId.EventSinkFaulted"/>.
    /// </summary>
    public long Count { get; init; }

    /// <summary>
    /// The event this event reports on, or the default id (0): the suppressed id of <see cref="RpcEventId.EventsSuppressed"/>
    /// (0 for the shared consumer bucket), or the event being delivered when a sink faulted.
    /// </summary>
    public RpcEventId RelatedId { get; init; }

    /// <summary>A duration, or <see cref="TimeSpan.Zero"/>.</summary>
    public TimeSpan Duration { get; init; }

    /// <summary>Message flags, or <see cref="RpcMessageFlags.None"/>.</summary>
    public RpcMessageFlags Flags { get; init; }

    /// <summary>
    /// The trace id (§13.2). When an emitter leaves it at the default, the hub fills it from <see cref="Activity.Current"/>
    /// at delivery, if there is one. The event has no span id, as §13.2 specifies.
    /// </summary>
    public ActivityTraceId TraceId { get; init; }

    /// <summary>A redacted payload excerpt (§13.5). The hub currently clears it on every event.</summary>
    public ReadOnlySpan<byte> Excerpt { get; init; }

    /// <summary>The exception for interceptor faults, sink faults and unexpected transport failures, attached as is.</summary>
    public Exception? Exception { get; init; }

    /// <summary>
    /// Writes a one-line human-readable description without allocating. The text omits the timestamp, which loggers add.
    /// When <paramref name="destination"/> is too short, the text ends after the last whole field that fits. If the
    /// header (name, id, level and category) does not fit, nothing is written.
    /// </summary>
    /// <param name="destination">The buffer to write into.</param>
    /// <returns>The number of characters written.</returns>
    public int FormatMessage(Span<char> destination)
    {
        var writer = new TextWriter(destination);
        int index = RpcEventCatalogue.IndexOf(Id.Value);
        writer.Append(index >= 0 ? RpcEventCatalogue.NameAt(index) : "Event");
        writer.Append(" (");
        writer.Append(Id.Value);
        writer.Append(") ");
        writer.AppendName(LevelName(Level), (int)Level);
        writer.Append(" ");
        writer.AppendName(CategoryName(Category), (int)Category);

        if (ExchangeId != 0)
        {
            writer.BeginField(" exchange=");
            writer.Append(ExchangeId);
        }

        if (ConnectionId != 0)
        {
            writer.BeginField(" connection=");
            writer.Append(ConnectionId);
        }

        if (MessageIndex >= 0)
        {
            writer.BeginField(" message=");
            writer.Append(MessageIndex);
        }

        if (!MethodName.IsEmpty)
        {
            writer.BeginField(" method=");
            writer.AppendUtf8(MethodName);
        }

        if (StatusKind != RpcStatusKind.None)
        {
            writer.BeginField(" status=");
            writer.AppendName(StatusKindName(StatusKind), (int)StatusKind);
            writer.Append(":");
            writer.Append(Status);
        }

        if (ErrorCode != 0)
        {
            writer.BeginField(" code=");
            writer.Append(ErrorCode);
        }

        if (HttpStatus != 0)
        {
            writer.BeginField(" http=");
            writer.Append(HttpStatus);
        }

        if (Bytes != 0)
        {
            writer.BeginField(" bytes=");
            writer.Append(Bytes);
        }

        if (Count != 0)
        {
            writer.BeginField(" count=");
            writer.Append(Count);
        }

        if (RelatedId != default)
        {
            int related = RpcEventCatalogue.IndexOf(RelatedId.Value);
            writer.BeginField(" related=");
            writer.Append(related >= 0 ? RpcEventCatalogue.NameAt(related) : "Event");
            writer.Append("(");
            writer.Append(RelatedId.Value);
            writer.Append(")");
        }

        if (Duration != TimeSpan.Zero)
        {
            writer.BeginField(" duration=");
            writer.Append(Duration.TotalMilliseconds, "0.###");
            writer.Append("ms");
        }

        if (Flags != RpcMessageFlags.None)
        {
            writer.BeginField(" flags=0x");
            writer.Append((ulong)Flags, "x");
        }

        if (TraceId != default)
        {
            writer.BeginField(" trace=");
            writer.AppendTraceId(TraceId);
        }

        if (Exception is not null)
        {
            // Type.Name is cached by the runtime after its first use; the message is left out because building it can allocate.
            writer.BeginField(" exception=");
            writer.Append(Exception.GetType().Name);
        }

        return writer.Written;
    }

    private static string? LevelName(RpcEventLevel level) => level switch
    {
        RpcEventLevel.Trace => "Trace",
        RpcEventLevel.Debug => "Debug",
        RpcEventLevel.Information => "Information",
        RpcEventLevel.Warning => "Warning",
        RpcEventLevel.Error => "Error",
        RpcEventLevel.Critical => "Critical",
        _ => null,
    };

    private static string? CategoryName(RpcEventCategory category) => category switch
    {
        RpcEventCategory.None => "None",
        RpcEventCategory.Ingest => "Ingest",
        RpcEventCategory.Parse => "Parse",
        RpcEventCategory.Classification => "Classification",
        RpcEventCategory.Disposition => "Disposition",
        RpcEventCategory.Transport => "Transport",
        RpcEventCategory.Correlation => "Correlation",
        RpcEventCategory.WebSocket => "WebSocket",
        RpcEventCategory.Subscription => "Subscription",
        RpcEventCategory.Pipeline => "Pipeline",
        RpcEventCategory.Resources => "Resources",
        RpcEventCategory.Diagnostics => "Diagnostics",
        RpcEventCategory.Consumer => "Consumer",
        _ => null,
    };

    private static string? StatusKindName(RpcStatusKind kind) => kind switch
    {
        RpcStatusKind.Parse => "Parse",
        RpcStatusKind.Message => "Message",
        RpcStatusKind.Transport => "Transport",
        RpcStatusKind.Correlation => "Correlation",
        RpcStatusKind.WebSocketClose => "WebSocketClose",
        RpcStatusKind.View => "View",
        _ => null,
    };

    /// <summary>
    /// Appends text to a span one field at a time. A field that does not fit is rolled back whole, and nothing is
    /// appended after it, so the output never ends in a label without its value. The header is the first field.
    /// </summary>
    private ref struct TextWriter(Span<char> destination)
    {
        private readonly Span<char> _destination = destination;
        private int _written;
        private int _fieldStart;
        private bool _full;

        public readonly int Written => _written;

        public void BeginField(scoped ReadOnlySpan<char> label)
        {
            _fieldStart = _written;
            Append(label);
        }

        public void Append(scoped ReadOnlySpan<char> text)
        {
            if (!_full && text.TryCopyTo(_destination[_written..]))
            {
                _written += text.Length;
            }
            else
            {
                Fail();
            }
        }

        public void Append<T>(T value, scoped ReadOnlySpan<char> format = default)
            where T : struct, ISpanFormattable
        {
            if (!_full && value.TryFormat(_destination[_written..], out int written, format, CultureInfo.InvariantCulture))
            {
                _written += written;
            }
            else
            {
                Fail();
            }
        }

        public void AppendName(string? name, int fallback)
        {
            if (name is not null)
            {
                Append(name);
            }
            else
            {
                Append(fallback);
            }
        }

        public void AppendUtf8(scoped ReadOnlySpan<byte> utf8)
        {
            if (!_full
                && Utf8.ToUtf16(utf8, _destination[_written..], out _, out int written, replaceInvalidSequences: true)
                    == OperationStatus.Done)
            {
                _written += written;
            }
            else
            {
                Fail();
            }
        }

        public void AppendTraceId(ActivityTraceId traceId)
        {
            Span<byte> bytes = stackalloc byte[16];
            traceId.CopyTo(bytes);
            if (!_full && Convert.TryToHexStringLower(bytes, _destination[_written..], out int written))
            {
                _written += written;
            }
            else
            {
                Fail();
            }
        }

        private void Fail()
        {
            if (!_full)
            {
                _written = _fieldStart;
                _full = true;
            }
        }
    }
}
