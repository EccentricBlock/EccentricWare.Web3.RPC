namespace EccentricWare.Web3.RPC.Diagnostics;

/// <summary>
/// The §13.4 catalogue as a dense table. Ids fall in groups by thousand, and each group runs contiguously from x001,
/// so <see cref="IndexOf"/> maps an id to its row with arithmetic and two table reads.
/// </summary>
internal static class RpcEventCatalogue
{
    internal const int Count = 37;

    internal const int EventsSuppressedIndex = 35;
    internal const int EventSinkFaultedIndex = 36;

    // The hub keeps one enabled bit per row in a ulong; this constant stops compiling if the catalogue outgrows it.
    private const uint FitsInEnabledMask = 64 - Count;

    private const byte NoGroup = byte.MaxValue;

    private static readonly Entry[] Entries =
    [
        new(1001, "PayloadRejected", RpcEventLevel.Warning, RpcEventCategory.Ingest),
        new(1002, "MessageRejected", RpcEventLevel.Information, RpcEventCategory.Parse),
        new(1003, "SuspiciousInput", RpcEventLevel.Warning, RpcEventCategory.Parse),
        new(1004, "PayloadParsed", RpcEventLevel.Debug, RpcEventCategory.Parse),
        new(1005, "IngestTimeout", RpcEventLevel.Warning, RpcEventCategory.Ingest),
        new(1006, "ResourceExhausted", RpcEventLevel.Warning, RpcEventCategory.Resources),
        new(2001, "UnlistedMethod", RpcEventLevel.Information, RpcEventCategory.Classification),
        new(2002, "MethodFoldVariant", RpcEventLevel.Warning, RpcEventCategory.Classification),
        new(2003, "UndecidedMessage", RpcEventLevel.Warning, RpcEventCategory.Disposition),
        new(3001, "RequestSent", RpcEventLevel.Debug, RpcEventCategory.Transport),
        new(3002, "ResponseReceived", RpcEventLevel.Debug, RpcEventCategory.Transport),
        new(3003, "TransportFailed", RpcEventLevel.Error, RpcEventCategory.Transport),
        new(3004, "UpstreamTimeout", RpcEventLevel.Warning, RpcEventCategory.Transport),
        new(3005, "ResponseTooLarge", RpcEventLevel.Warning, RpcEventCategory.Transport),
        new(3006, "HttpStatusError", RpcEventLevel.Warning, RpcEventCategory.Transport),
        new(4001, "CorrelationFailed", RpcEventLevel.Error, RpcEventCategory.Correlation),
        new(4002, "UpstreamBatchRejected", RpcEventLevel.Warning, RpcEventCategory.Correlation),
        new(4003, "UpstreamTruncated", RpcEventLevel.Warning, RpcEventCategory.Correlation),
        new(4004, "LateResponse", RpcEventLevel.Information, RpcEventCategory.Correlation),
        new(4005, "ForwardFailed", RpcEventLevel.Warning, RpcEventCategory.Correlation),
        new(5001, "WebSocketConnected", RpcEventLevel.Information, RpcEventCategory.WebSocket),
        // §13.4 lists "Information / Warning": Information is the default, and the P7 emitter raises abnormal closes.
        // P7 constraint: IsEnabled(id, out level) gates on Information, so for an abnormal close the emitter must check
        // IsEnabled(Warning, WebSocket) directly and raise with max(effective level, Warning).
        new(5002, "WebSocketClosed", RpcEventLevel.Information, RpcEventCategory.WebSocket),
        new(5003, "WebSocketReconnecting", RpcEventLevel.Warning, RpcEventCategory.WebSocket),
        new(5004, "MessageTooLarge", RpcEventLevel.Warning, RpcEventCategory.WebSocket),
        new(5005, "BackpressureOverflow", RpcEventLevel.Warning, RpcEventCategory.WebSocket),
        new(5006, "SubscriptionCreated", RpcEventLevel.Debug, RpcEventCategory.Subscription),
        new(5007, "SubscriptionLost", RpcEventLevel.Warning, RpcEventCategory.Subscription),
        new(5008, "NotificationDropped", RpcEventLevel.Information, RpcEventCategory.Subscription),
        new(5009, "UnknownSubscription", RpcEventLevel.Warning, RpcEventCategory.Subscription),
        new(5010, "UnattributedError", RpcEventLevel.Warning, RpcEventCategory.WebSocket),
        new(5011, "CallOutcomeUnknown", RpcEventLevel.Warning, RpcEventCategory.WebSocket),
        new(6001, "InterceptorFaulted", RpcEventLevel.Error, RpcEventCategory.Pipeline),
        new(6002, "InterceptorTimedOut", RpcEventLevel.Warning, RpcEventCategory.Pipeline),
        new(6003, "MessageRejectedByInterceptor", RpcEventLevel.Information, RpcEventCategory.Pipeline),
        new(6004, "ResponseMutated", RpcEventLevel.Debug, RpcEventCategory.Pipeline),
        new(9001, "EventsSuppressed", RpcEventLevel.Warning, RpcEventCategory.Diagnostics),
        new(9002, "EventSinkFaulted", RpcEventLevel.Error, RpcEventCategory.Diagnostics),
    ];

    // Indexed by id / 1000: the row of the group's x001 id, and the group's size.
    private static ReadOnlySpan<byte> GroupStart => [NoGroup, 0, 6, 9, 15, 20, 31, NoGroup, NoGroup, 35];

    private static ReadOnlySpan<byte> GroupSize => [0, 6, 3, 6, 5, 11, 4, 0, 0, 2];

    /// <summary>Returns the catalogue row for an id, or -1 when the catalogue does not define it.</summary>
    internal static int IndexOf(int id)
    {
        uint group = (uint)id / 1000;
        if (group >= (uint)GroupSize.Length)
        {
            return -1;
        }

        uint offset = (uint)id - (group * 1000) - 1;
        return offset < GroupSize[(int)group] ? GroupStart[(int)group] + (int)offset : -1;
    }

    internal static int IdAt(int index) => Entries[index].Id;

    internal static string NameAt(int index) => Entries[index].Name;

    internal static RpcEventLevel DefaultLevelAt(int index) => Entries[index].Level;

    internal static RpcEventCategory CategoryAt(int index) => Entries[index].Category;

    private readonly record struct Entry(int Id, string Name, RpcEventLevel Level, RpcEventCategory Category);
}
