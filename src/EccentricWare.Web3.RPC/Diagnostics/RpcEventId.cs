using System.Diagnostics.CodeAnalysis;
using System.Globalization;

namespace EccentricWare.Web3.RPC.Diagnostics;

/// <summary>
/// The stable numeric id of an event (§13.4). The library's ids are fixed once 1.0 ships.
/// Consumer events use ids of <see cref="MinConsumerId"/> or more.
/// </summary>
public readonly struct RpcEventId : IEquatable<RpcEventId>
{
    /// <summary>The lowest id a consumer event may use (60000).</summary>
    public const int MinConsumerId = 60000;

    /// <summary>Creates an id from its numeric value.</summary>
    /// <param name="value">The numeric id.</param>
    public RpcEventId(int value) => Value = value;

    /// <summary>The numeric id.</summary>
    public int Value { get; }

    /// <summary>1001: the envelope status is not <c>Success</c> (Warning, Ingest).</summary>
    public static RpcEventId PayloadRejected => new(1001);

    /// <summary>1002: a message status is not <c>Success</c> (Information, Parse).</summary>
    public static RpcEventId MessageRejected => new(1002);

    /// <summary>1003: a message carries a flag in <c>RpcFlagSets.Suspicious</c> (Warning, Parse).</summary>
    public static RpcEventId SuspiciousInput => new(1003);

    /// <summary>1004: a parse finished; carries message count, bytes and duration (Debug, Parse).</summary>
    public static RpcEventId PayloadParsed => new(1004);

    /// <summary>1005: reading a payload timed out (Warning, Ingest).</summary>
    public static RpcEventId IngestTimeout => new(1005);

    /// <summary>1006: a budget refusal, such as <c>ResourceExhausted</c> or <c>ArenaExhausted</c> (Warning, Resources).</summary>
    public static RpcEventId ResourceExhausted => new(1006);

    /// <summary>2001: a message matched no descriptor (Information, Classification).</summary>
    public static RpcEventId UnlistedMethod => new(2001);

    /// <summary>2002: a fold-variant method name (Warning, Classification).</summary>
    public static RpcEventId MethodFoldVariant => new(2002);

    /// <summary>2003: a message was still undecided at merge time (Warning, Disposition).</summary>
    public static RpcEventId UndecidedMessage => new(2003);

    /// <summary>3001: an upstream send started (Debug, Transport).</summary>
    public static RpcEventId RequestSent => new(3001);

    /// <summary>3002: an upstream response was parsed (Debug, Transport).</summary>
    public static RpcEventId ResponseReceived => new(3002);

    /// <summary>3003: a transport failure not covered by 3004-3006 (Error, Transport).</summary>
    public static RpcEventId TransportFailed => new(3003);

    /// <summary>3004: an upstream call timed out (Warning, Transport).</summary>
    public static RpcEventId UpstreamTimeout => new(3004);

    /// <summary>3005: an upstream response exceeded its size limit (Warning, Transport).</summary>
    public static RpcEventId ResponseTooLarge => new(3005);

    /// <summary>3006: a non-2xx HTTP status (Warning, Transport).</summary>
    public static RpcEventId HttpStatusError => new(3006);

    /// <summary>4001: correlation failed (Error, Correlation).</summary>
    public static RpcEventId CorrelationFailed => new(4001);

    /// <summary>4002: the upstream rejected a whole batch (Warning, Correlation).</summary>
    public static RpcEventId UpstreamBatchRejected => new(4002);

    /// <summary>4003: the upstream cut a batch off with -32002 or -32003 (Warning, Correlation).</summary>
    public static RpcEventId UpstreamTruncated => new(4003);

    /// <summary>4004: a WebSocket response arrived for a cancelled or timed-out call (Information, Correlation).</summary>
    public static RpcEventId LateResponse => new(4004);

    /// <summary>4005: the merger substituted an error for a forwarded message (Warning, Correlation).</summary>
    public static RpcEventId ForwardFailed => new(4005);

    /// <summary>5001: a WebSocket connected (Information, WebSocket).</summary>
    public static RpcEventId WebSocketConnected => new(5001);

    /// <summary>5002: a WebSocket closed (Information by default; the emitter raises abnormal closes to Warning).</summary>
    public static RpcEventId WebSocketClosed => new(5002);

    /// <summary>5003: a WebSocket is reconnecting (Warning, WebSocket).</summary>
    public static RpcEventId WebSocketReconnecting => new(5003);

    /// <summary>5004: a WebSocket message was too large (close 1009) (Warning, WebSocket).</summary>
    public static RpcEventId MessageTooLarge => new(5004);

    /// <summary>5005: an inbound or outbound queue overflowed (Warning, WebSocket).</summary>
    public static RpcEventId BackpressureOverflow => new(5005);

    /// <summary>5006: a subscription was created (Debug, Subscription).</summary>
    public static RpcEventId SubscriptionCreated => new(5006);

    /// <summary>5007: a subscription was lost (Warning, Subscription).</summary>
    public static RpcEventId SubscriptionLost => new(5007);

    /// <summary>5008: a notification was dropped (Information, Subscription).</summary>
    public static RpcEventId NotificationDropped => new(5008);

    /// <summary>5009: a notification arrived for an unregistered subscription (Warning, Subscription).</summary>
    public static RpcEventId UnknownSubscription => new(5009);

    /// <summary>5010: an upstream error frame had <c>id: null</c> (Warning, WebSocket).</summary>
    public static RpcEventId UnattributedError => new(5010);

    /// <summary>5011: a sent call failed by disconnect (Warning, WebSocket).</summary>
    public static RpcEventId CallOutcomeUnknown => new(5011);

    /// <summary>6001: an interceptor threw; the exception is attached (Error, Pipeline).</summary>
    public static RpcEventId InterceptorFaulted => new(6001);

    /// <summary>6002: an interceptor exceeded its time budget (Warning, Pipeline).</summary>
    public static RpcEventId InterceptorTimedOut => new(6002);

    /// <summary>6003: an interceptor changed a disposition to <c>Reject</c> (Information, Pipeline).</summary>
    public static RpcEventId MessageRejectedByInterceptor => new(6003);

    /// <summary>6004: a response action other than <c>Continue</c> (Debug, Pipeline).</summary>
    public static RpcEventId ResponseMutated => new(6004);

    /// <summary>9001: rate-limit summary for one id; see <see cref="RpcEvent.RelatedId"/> and <see cref="RpcEvent.Count"/> (Warning, Diagnostics).</summary>
    public static RpcEventId EventsSuppressed => new(9001);

    /// <summary>9002: a sink threw; the exception is attached (Error, Diagnostics).</summary>
    public static RpcEventId EventSinkFaulted => new(9002);

    /// <summary>Tests two ids for equality.</summary>
    /// <param name="left">The first id.</param>
    /// <param name="right">The second id.</param>
    /// <returns><see langword="true"/> when the values match.</returns>
    public static bool operator ==(RpcEventId left, RpcEventId right) => left.Value == right.Value;

    /// <summary>Tests two ids for inequality.</summary>
    /// <param name="left">The first id.</param>
    /// <param name="right">The second id.</param>
    /// <returns><see langword="true"/> when the values differ.</returns>
    public static bool operator !=(RpcEventId left, RpcEventId right) => left.Value != right.Value;

    /// <inheritdoc/>
    public bool Equals(RpcEventId other) => Value == other.Value;

    /// <inheritdoc/>
    public override bool Equals([NotNullWhen(true)] object? obj) => obj is RpcEventId other && Equals(other);

    /// <inheritdoc/>
    public override int GetHashCode() => Value;

    /// <summary>Returns the catalogue name, or the number for ids outside the catalogue.</summary>
    /// <returns>The name or number.</returns>
    public override string ToString()
    {
        int index = RpcEventCatalogue.IndexOf(Value);
        return index >= 0 ? RpcEventCatalogue.NameAt(index) : Value.ToString(CultureInfo.InvariantCulture);
    }
}
