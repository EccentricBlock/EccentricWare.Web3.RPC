using System.Buffers;
using System.Diagnostics;
using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using System.Runtime.CompilerServices;
using System.Text;
using EccentricWare.Web3.RPC.Methods;

namespace EccentricWare.Web3.RPC.Diagnostics;

/// <summary>
/// Fans events out to <see cref="IRpcEventSink"/>s in registration order (§13.3). A hub is immutable once built and safe
/// to share across threads. It checks a level and category mask, computed when it is built, before any event is built,
/// so a disabled event costs one mask test. It contains sink exceptions, rate-limits events at
/// <see cref="RpcEventLevel.Warning"/> and below per id, and never throws while emitting.
/// </summary>
public sealed class RpcEventHub
{
    /// <summary>The default rate limit: 100 events per second per id, for <see cref="RpcEventLevel.Warning"/> and below.</summary>
    public const int DefaultRateLimit = 100;

    /// <summary>The most bytes an escaped unlisted method name may take (§13.5).</summary>
    internal const int MaxUnlistedMethodNameBytes = 64;

    internal static readonly TimeSpan SuppressionSummaryPeriod = TimeSpan.FromSeconds(10);
    internal static readonly TimeSpan SinkFaultReportPeriod = TimeSpan.FromMinutes(1);

    private const int ConsumerBucket = RpcEventCatalogue.Count;
    private const int LevelCount = (int)RpcEventLevel.Critical + 1;

    private static readonly RpcEventCategory[] Categories =
    [
        RpcEventCategory.Ingest, RpcEventCategory.Parse, RpcEventCategory.Classification, RpcEventCategory.Disposition,
        RpcEventCategory.Transport, RpcEventCategory.Correlation, RpcEventCategory.WebSocket, RpcEventCategory.Subscription,
        RpcEventCategory.Pipeline, RpcEventCategory.Resources, RpcEventCategory.Diagnostics, RpcEventCategory.Consumer,
    ];

    /// <summary>Nested deliveries allowed on one thread: an event, plus one event raised while it is delivered.</summary>
    internal const int MaxDeliveryDepth = 2;

    private static long _lastExchangeId;

    // Sinks that emit from inside OnEvent re-enter the hub on the same thread; past MaxDeliveryDepth the nested
    // event is dropped, so a re-entrant sink cannot recurse until the stack overflows (which nothing can catch).
    [ThreadStatic]
    private static int _deliveryDepth;

    // Every field below is assigned in the constructor and never reassigned. The runtime publishes constructor stores
    // before the hub reference, so other threads see them without fences. Only the counters and throttles mutate.
    private readonly IRpcEventSink[] _sinks;
    private readonly ushort[] _categoryMaskByLevel;
    private readonly RpcEventLevel[] _levels;
    private readonly ulong _enabledCatalogue;
    private readonly RpcEventRateLimiter? _limiter;
    private readonly TimeProvider _time;
    private readonly long _faultReportPeriod;
    // Per registration slot: a sink added twice is throttled, and reported, separately for each slot.
    private readonly long[] _nextFaultReport;
    private readonly long[] _faultsSinceReport;
    private long _sinkFaultCount;
    private long _nestedEventsDropped;
    private long _clockFaultCount;

    private RpcEventHub(Builder builder, TimeProvider time)
    {
        _sinks = [.. builder.Sinks];
        _time = time;
        RateLimit = builder.RateLimitPerSecond;
        IncludeUnlistedMethodNames = builder.UnlistedMethodNames;

        _categoryMaskByLevel = new ushort[LevelCount];
        foreach (IRpcEventSink sink in _sinks)
        {
            for (int level = 0; level < LevelCount; level++)
            {
                foreach (RpcEventCategory category in Categories)
                {
                    if (SinkAccepts(sink, (RpcEventLevel)level, category))
                    {
                        _categoryMaskByLevel[level] |= (ushort)category;
                    }
                }
            }
        }

        _levels = new RpcEventLevel[RpcEventCatalogue.Count];
        for (int i = 0; i < _levels.Length; i++)
        {
            _levels[i] = builder.LevelOverrides.TryGetValue(RpcEventCatalogue.IdAt(i), out RpcEventLevel level)
                ? level
                : RpcEventCatalogue.DefaultLevelAt(i);
            if (IsEnabled(_levels[i], RpcEventCatalogue.CategoryAt(i)))
            {
                _enabledCatalogue |= 1UL << i;
            }
        }

        if (RateLimit > 0)
        {
            _limiter = new RpcEventRateLimiter(RateLimit, RpcEventCatalogue.Count + 1, SuppressionSummaryPeriod);
        }

        _faultReportPeriod = SinkFaultReportPeriod.Ticks;
        _nextFaultReport = new long[_sinks.Length];
        _faultsSinceReport = new long[_sinks.Length];
    }

    /// <summary>A hub with no sinks. Every event is disabled.</summary>
    public static RpcEventHub Disabled { get; } = new Builder().Build();

    /// <summary>The per-id rate limit, in events per second, for <see cref="RpcEventLevel.Warning"/> and below. 0 means unlimited.</summary>
    public int RateLimit { get; }

    /// <summary>
    /// Whether events carry unlisted method names. When on, names are escaped and truncated to 64 bytes; when off
    /// (the default), they are delivered empty (§13.5).
    /// </summary>
    public bool IncludeUnlistedMethodNames { get; }

    /// <summary>The number of sink exceptions caught since the hub was built (for the P6 <c>ew.rpc.events.sink_faults</c> metric).</summary>
    internal long SinkFaultCount => Interlocked.Read(ref _sinkFaultCount);

    /// <summary>Events dropped because a sink raised them while deeper than <see cref="MaxDeliveryDepth"/>.</summary>
    internal long NestedEventsDropped => Interlocked.Read(ref _nestedEventsDropped);

    /// <summary>Events dropped because the <see cref="TimeProvider"/> threw.</summary>
    internal long ClockFaultCount => Interlocked.Read(ref _clockFaultCount);

    /// <summary>
    /// Returns the next process-wide exchange id. Ids start at 1 and increase strictly, in a single order shared by
    /// every thread and every hub.
    /// </summary>
    /// <returns>The new exchange id.</returns>
    public static long NextExchangeId() => Interlocked.Increment(ref _lastExchangeId);

    /// <summary>Says whether any sink accepted this level and any of these categories when the hub was built.</summary>
    /// <param name="level">The event level.</param>
    /// <param name="category">One or more categories.</param>
    /// <returns><see langword="true"/> when an event of this level and category would reach a sink.</returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public bool IsEnabled(RpcEventLevel level, RpcEventCategory category)
    {
        ushort[] masks = _categoryMaskByLevel;
        return (uint)level < (uint)masks.Length && (masks[(int)level] & (ushort)category) != 0;
    }

    /// <summary>
    /// Emits a consumer event. The event must use an id of <see cref="RpcEventId.MinConsumerId"/> or more, the
    /// <see cref="RpcEventCategory.Consumer"/> category and a defined level; anything else is dropped. Valid events at
    /// <see cref="RpcEventLevel.Warning"/> and below share one rate-limit bucket. This method never throws.
    /// Check <see cref="IsEnabled(RpcEventLevel, RpcEventCategory)"/> first to avoid building events nobody wants.
    /// </summary>
    /// <param name="e">The event.</param>
    /// <returns>
    /// <see langword="true"/> only when the event was delivered: at least one sink's
    /// <see cref="IRpcEventSink.OnEvent"/> received it and returned without throwing. <see langword="false"/> when it
    /// was rejected as invalid or dropped (§13.3, §20 DR7): no sink wants its level and category, every sink declined it
    /// at delivery, the rate limiter suppressed it, a sink emitted it while nested deeper than the hub allows, the hub's
    /// <see cref="TimeProvider"/> threw, or every sink that took it threw.
    /// </returns>
    public bool Emit(in RpcEvent e)
    {
        if (e.Id.Value < RpcEventId.MinConsumerId
            || e.Category != RpcEventCategory.Consumer
            || (uint)e.Level >= LevelCount)
        {
            return false;
        }

        return IsEnabled(e.Level, RpcEventCategory.Consumer) && PublishCore(in e, ConsumerBucket);
    }

    /// <summary>
    /// Library emit check: says whether a catalogue event is enabled and returns its effective level (after overrides).
    /// Build the event only when this returns true, then pass it to <see cref="Publish"/>.
    /// </summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal bool IsEnabled(RpcEventId id, out RpcEventLevel level)
    {
        ulong enabled = _enabledCatalogue;
        int index;
        if (enabled == 0 || (index = RpcEventCatalogue.IndexOf(id.Value)) < 0 || (enabled & (1UL << index)) == 0)
        {
            level = default;
            return false;
        }

        level = _levels[index];
        return true;
    }

    /// <summary>The effective level of a catalogue event, or null for ids outside the catalogue.</summary>
    internal RpcEventLevel? GetLevel(RpcEventId id)
    {
        int index = RpcEventCatalogue.IndexOf(id.Value);
        return index >= 0 ? _levels[index] : null;
    }

    /// <summary>Library emit path for catalogue events. Ids outside the catalogue are dropped.</summary>
    internal void Publish(in RpcEvent e)
    {
        int index = RpcEventCatalogue.IndexOf(e.Id.Value);
        Debug.Assert(index >= 0 && RpcEventCatalogue.CategoryAt(index) == e.Category, "Publish takes catalogue events only.");
        if (index >= 0 && IsEnabled(e.Level, e.Category))
        {
            PublishCore(in e, index);
        }
    }

    /// <summary>
    /// Escapes an unlisted method name for an event and truncates it to 64 bytes without splitting a code point or an
    /// escape. <c>"</c> and <c>\</c> are backslash-escaped; code points in categories Cc, Cf, Co, Cn, Zl and Zp (controls,
    /// bidirectional and other format characters, private-use, unassigned, line and paragraph separators) become
    /// <c>\uXXXX</c>, as a surrogate
    /// pair above U+FFFF; each byte of invalid UTF-8 becomes <c>\xHH</c>. Other text is copied unchanged.
    /// </summary>
    /// <returns>The number of bytes written to <paramref name="destination"/>.</returns>
    internal static int EscapeMethodName(ReadOnlySpan<byte> source, Span<byte> destination)
    {
        if (destination.Length > MaxUnlistedMethodNameBytes)
        {
            destination = destination[..MaxUnlistedMethodNameBytes];
        }

        int written = 0;
        while (!source.IsEmpty)
        {
            OperationStatus status = Rune.DecodeFromUtf8(source, out Rune rune, out int consumed);
            bool invalid = status != OperationStatus.Done;
            bool backslashEscape = !invalid && rune.Value is '"' or '\\';
            bool unicodeEscape = !invalid && !backslashEscape && NeedsUnicodeEscape(rune);
            int needed = invalid ? consumed * 4
                : backslashEscape ? 2
                : unicodeEscape ? (rune.IsBmp ? 6 : 12)
                : consumed;

            // Each item is written whole or not at all, so truncation never splits a code point or an escape.
            if (written + needed > destination.Length)
            {
                break;
            }

            Span<byte> output = destination.Slice(written, needed);
            if (invalid)
            {
                for (int i = 0; i < consumed; i++)
                {
                    WriteHexByteEscape(source[i], output[(i * 4)..]);
                }
            }
            else if (backslashEscape)
            {
                output[0] = (byte)'\\';
                output[1] = (byte)rune.Value;
            }
            else if (!unicodeEscape)
            {
                source[..consumed].CopyTo(output);
            }
            else if (rune.IsBmp)
            {
                WriteUnicodeEscape(rune.Value, output);
            }
            else
            {
                int scalar = rune.Value - 0x10000;
                WriteUnicodeEscape(0xD800 + (scalar >> 10), output);
                WriteUnicodeEscape(0xDC00 + (scalar & 0x3FF), output[6..]);
            }

            written += needed;
            source = source[consumed..];
        }

        return written;
    }

    // Unassigned and private-use code points are escaped too: a later Unicode version may make an unassigned one a format character.
    private static bool NeedsUnicodeEscape(Rune rune) => Rune.GetUnicodeCategory(rune) is
        UnicodeCategory.Control or UnicodeCategory.Format or UnicodeCategory.LineSeparator or UnicodeCategory.ParagraphSeparator
        or UnicodeCategory.PrivateUse or UnicodeCategory.OtherNotAssigned;

    private static void WriteHexByteEscape(byte value, Span<byte> destination)
    {
        ReadOnlySpan<byte> hex = JsonGrammar.HexDigits;
        destination[0] = (byte)'\\';
        destination[1] = (byte)'x';
        destination[2] = hex[value >> 4];
        destination[3] = hex[value & 0xF];
    }

    private static void WriteUnicodeEscape(int value, Span<byte> destination)
    {
        ReadOnlySpan<byte> hex = JsonGrammar.HexDigits;
        destination[0] = (byte)'\\';
        destination[1] = (byte)'u';
        destination[2] = hex[(value >> 12) & 0xF];
        destination[3] = hex[(value >> 8) & 0xF];
        destination[4] = hex[(value >> 4) & 0xF];
        destination[5] = hex[value & 0xF];
    }

    // Build-time only. A sink that throws here is treated as interested, so the fault surfaces on delivery and is reported.
    [SuppressMessage("Design", "CA1031:Do not catch general exception types", Justification = "Sink exceptions are contained (§13.3).")]
    private static bool SinkAccepts(IRpcEventSink sink, RpcEventLevel level, RpcEventCategory category)
    {
        try
        {
            return sink.IsEnabled(level, category);
        }
        catch (Exception)
        {
            return true;
        }
    }

    // The hub reads its clock once per event: the same instant stamps the event and drives the rate limiter.
    // Returns whether a sink took the event (§20 DR7): false when nested too deep, the clock threw, the limiter
    // suppressed it, or no sink accepted it without throwing.
    private bool PublishCore(in RpcEvent e, int bucket)
    {
        // Drop a too-deep nested event before it takes a token or a due summary; those would be consumed, then lost.
        if (_deliveryDepth >= MaxDeliveryDepth)
        {
            Interlocked.Increment(ref _nestedEventsDropped);
            return false;
        }

        RpcEventRateLimiter? limiter = _limiter;
        DateTimeOffset now = e.Timestamp;
        if (limiter is null)
        {
            if (now == default && !TryReadClock(out now))
            {
                return false;
            }

            return Deliver(in e, now);
        }

        if (!TryReadClock(out now))
        {
            return false;
        }

        long ticks = now.UtcTicks;
        bool delivered = false;
        if (e.Level > RpcEventLevel.Warning || limiter.TryAcquire(bucket, ticks))
        {
            delivered = Deliver(in e, now);
        }
        else
        {
            limiter.RecordSuppressed(bucket, ticks);
        }

        // Any event can flush a due summary, so one is not held back when only errors follow a flood.
        // The hub runs no timer: after the last event, counts wait for the next one.
        if (limiter.TryBeginSummary(ticks))
        {
            ReportSuppressed(limiter, now);
        }

        return delivered;
    }

    // The TimeProvider is consumer code; a throwing clock drops the event instead of escaping Emit.
    [SuppressMessage("Design", "CA1031:Do not catch general exception types", Justification = "Consumer clock faults are contained.")]
    private bool TryReadClock(out DateTimeOffset now)
    {
        try
        {
            now = _time.GetUtcNow();
            return true;
        }
        catch (Exception)
        {
            Interlocked.Increment(ref _clockFaultCount);
            now = default;
            return false;
        }
    }

    private bool Deliver(in RpcEvent e, DateTimeOffset now)
    {
        // §13.2: an event the emitter left without a trace id gets the current activity's. Reading Activity.Current is
        // an async-local read, so an event with no activity allocates nothing.
        ActivityTraceId traceId = e.TraceId;
        if (traceId == default && Activity.Current is { } activity)
        {
            traceId = activity.TraceId;
        }

        bool deliverAsIs = e.Timestamp != default && traceId == e.TraceId && e.Excerpt.IsEmpty
            && (e.MethodName.IsEmpty || e.MethodId != RpcMethodId.None);
        return deliverAsIs
            ? DeliverToSinks(in e, skipSink: -1)
            : DeliverSanitised(in e, now, traceId);
    }

    // Stamps the time and trace id, applies the unlisted-name rule and clears the excerpt (§13.5), then delivers the copy.
    // shortcut: Excerpt is always cleared, add IncludeExcerpts and MaxExcerptBytes with RpcRedactor in P5.
    [SkipLocalsInit]
    private bool DeliverSanitised(in RpcEvent e, DateTimeOffset now, ActivityTraceId traceId)
    {
        Span<byte> nameBuffer = stackalloc byte[MaxUnlistedMethodNameBytes];
        scoped ReadOnlySpan<byte> name = e.MethodName;
        if (e.MethodId == RpcMethodId.None && !name.IsEmpty)
        {
            name = IncludeUnlistedMethodNames ? nameBuffer[..EscapeMethodName(name, nameBuffer)] : default;
        }

        RpcEvent sanitised = e with
        {
            Timestamp = e.Timestamp != default ? e.Timestamp : now,
            TraceId = traceId,
            MethodName = name,
            Excerpt = default,
        };
        return DeliverToSinks(in sanitised, skipSink: -1);
    }

    // skipSink >= 0 marks the delivery of a fault report: that sink is skipped, and faults here are counted, not reported.
    // Returns whether at least one sink's OnEvent returned normally: the delivery Emit reports (§20 DR7).
    [SuppressMessage("Design", "CA1031:Do not catch general exception types", Justification = "Sink exceptions are contained (§13.3).")]
    private bool DeliverToSinks(in RpcEvent e, int skipSink)
    {
        if (_deliveryDepth >= MaxDeliveryDepth)
        {
            Interlocked.Increment(ref _nestedEventsDropped);
            return false;
        }

        bool delivered = false;
        _deliveryDepth++;
        try
        {
            IRpcEventSink[] sinks = _sinks;
            for (int i = 0; i < sinks.Length; i++)
            {
                if (i == skipSink)
                {
                    continue;
                }

                try
                {
                    IRpcEventSink sink = sinks[i];
                    if (sink.IsEnabled(e.Level, e.Category))
                    {
                        sink.OnEvent(in e);
                        delivered = true;
                    }
                }
                catch (Exception exception)
                {
                    OnSinkFault(i, exception, in e, report: skipSink < 0);
                }
            }
        }
        finally
        {
            _deliveryDepth--;
        }

        return delivered;
    }

    private void OnSinkFault(int sink, Exception exception, in RpcEvent faulted, bool report)
    {
        Interlocked.Increment(ref _sinkFaultCount);
        Interlocked.Increment(ref _faultsSinceReport[sink]);

        // At the maximum depth the report itself would be dropped, so leave the throttle and the pending count alone;
        // the count carries into the next report.
        if (!report || _deliveryDepth >= MaxDeliveryDepth)
        {
            return;
        }

        // A next-report time more than one period (plus tolerance) ahead means the wall clock stepped back; report now.
        if (!TryReadClock(out DateTimeOffset now))
        {
            return;
        }

        long ticks = now.UtcTicks;
        long next = Volatile.Read(ref _nextFaultReport[sink]);
        if ((ticks < next && next - ticks <= _faultReportPeriod + RpcEventRateLimiter.ClockStepTolerance)
            || Interlocked.CompareExchange(ref _nextFaultReport[sink], ticks + _faultReportPeriod, next) != next)
        {
            return;
        }

        long count = Interlocked.Exchange(ref _faultsSinceReport[sink], 0);
        RpcEventLevel level = _levels[RpcEventCatalogue.EventSinkFaultedIndex];
        if (!IsEnabled(level, RpcEventCategory.Diagnostics))
        {
            return;
        }

        var faultEvent = new RpcEvent(RpcEventId.EventSinkFaulted, level, RpcEventCategory.Diagnostics)
        {
            Timestamp = now,
            ExchangeId = faulted.ExchangeId,
            ConnectionId = faulted.ConnectionId,
            MessageIndex = faulted.MessageIndex,
            RelatedId = faulted.Id,
            Count = count,
            TraceId = faulted.TraceId,
            Exception = exception,
        };
        DeliverToSinks(in faultEvent, skipSink: sink);
    }

    // The hub's own summaries bypass the rate limiter, so they cannot suppress themselves.
    private void ReportSuppressed(RpcEventRateLimiter limiter, DateTimeOffset now)
    {
        RpcEventLevel level = _levels[RpcEventCatalogue.EventsSuppressedIndex];
        bool enabled = IsEnabled(level, RpcEventCategory.Diagnostics);
        for (int bucket = 0; bucket < limiter.BucketCount; bucket++)
        {
            long suppressed = limiter.TakeSuppressed(bucket);
            if (suppressed == 0 || !enabled)
            {
                continue;
            }

            var summary = new RpcEvent(RpcEventId.EventsSuppressed, level, RpcEventCategory.Diagnostics)
            {
                Timestamp = now,
                RelatedId = bucket == ConsumerBucket ? default : new RpcEventId(RpcEventCatalogue.IdAt(bucket)),
                Count = suppressed,
            };
            DeliverToSinks(in summary, skipSink: -1);
        }
    }

    /// <summary>
    /// Configures and builds an <see cref="RpcEventHub"/>. A builder is not thread-safe; the hub it builds is.
    /// <see cref="Build()"/> copies the configuration, so later changes do not affect hubs already built.
    /// </summary>
    [SuppressMessage("Design", "CA1034:Nested types should not be visible", Justification = "Nested builder, as RpcOptions.Builder (§4.6).")]
    public sealed class Builder
    {
        internal List<IRpcEventSink> Sinks { get; } = [];

        internal Dictionary<int, RpcEventLevel> LevelOverrides { get; } = [];

        internal int RateLimitPerSecond { get; private set; } = DefaultRateLimit;

        internal bool UnlistedMethodNames { get; private set; }

        internal TimeProvider Time { get; private set; } = TimeProvider.System;

        /// <summary>Whether <see cref="UseTimeProvider"/> was called, even with <see cref="TimeProvider.System"/>.</summary>
        internal bool TimeSet { get; private set; }

        /// <summary>Adds a sink. Sinks receive events in the order they were added.</summary>
        /// <param name="sink">The sink.</param>
        /// <returns>This builder.</returns>
        /// <exception cref="ArgumentNullException"><paramref name="sink"/> is null.</exception>
        public Builder AddSink(IRpcEventSink sink)
        {
            ArgumentNullException.ThrowIfNull(sink);
            Sinks.Add(sink);
            return this;
        }

        /// <summary>Overrides the level of a catalogue event (§13.4).</summary>
        /// <param name="id">A catalogue id. Consumer events set their own level.</param>
        /// <param name="level">The new level.</param>
        /// <returns>This builder.</returns>
        /// <exception cref="ArgumentOutOfRangeException">The id is not in the catalogue, or the level is undefined.</exception>
        public Builder SetLevel(RpcEventId id, RpcEventLevel level)
        {
            if (RpcEventCatalogue.IndexOf(id.Value) < 0)
            {
                throw new ArgumentOutOfRangeException(nameof(id), id.Value, "Only catalogue event levels can be overridden.");
            }

            if ((uint)level >= LevelCount)
            {
                throw new ArgumentOutOfRangeException(nameof(level), level, "Undefined event level.");
            }

            LevelOverrides[id.Value] = level;
            return this;
        }

        /// <summary>Sets the rate limit per id for <see cref="RpcEventLevel.Warning"/> and below. The default is 100.</summary>
        /// <param name="perSecondForWarningAndBelow">Events per second per id, at most 10,000,000; 0 means unlimited.</param>
        /// <returns>This builder.</returns>
        /// <exception cref="ArgumentOutOfRangeException">The value is negative or above 10,000,000.</exception>
        public Builder SetRateLimit(int perSecondForWarningAndBelow)
        {
            ArgumentOutOfRangeException.ThrowIfNegative(perSecondForWarningAndBelow);

            // The limiter schedules tokens in 100 ns ticks, so it cannot express more than one per tick.
            ArgumentOutOfRangeException.ThrowIfGreaterThan(perSecondForWarningAndBelow, (int)TimeSpan.TicksPerSecond);
            RateLimitPerSecond = perSecondForWarningAndBelow;
            return this;
        }

        /// <summary>Sets whether events carry escaped, truncated unlisted method names (§13.5). The default is off.</summary>
        /// <param name="value">Whether to include them.</param>
        /// <returns>This builder.</returns>
        public Builder IncludeUnlistedMethodNames(bool value)
        {
            UnlistedMethodNames = value;
            return this;
        }

        /// <summary>Sets the time source for timestamps, rate limiting and fault throttling. The default is <see cref="TimeProvider.System"/>.</summary>
        /// <param name="time">The time source.</param>
        /// <returns>This builder.</returns>
        /// <exception cref="ArgumentNullException"><paramref name="time"/> is null.</exception>
        public Builder UseTimeProvider(TimeProvider time)
        {
            ArgumentNullException.ThrowIfNull(time);
            Time = time;
            TimeSet = true;
            return this;
        }

        /// <summary>Builds the hub, asking each sink which levels and categories it wants.</summary>
        /// <returns>The hub.</returns>
        public RpcEventHub Build() => new(this, Time);

        /// <summary>
        /// Builds the hub on <paramref name="time"/> without changing this builder, so <see cref="RpcOptions"/> can
        /// impose its clock on a builder the consumer may reuse or share.
        /// </summary>
        /// <param name="time">The clock the hub uses.</param>
        /// <returns>The hub.</returns>
        internal RpcEventHub Build(TimeProvider time) => new(this, time);
    }
}
