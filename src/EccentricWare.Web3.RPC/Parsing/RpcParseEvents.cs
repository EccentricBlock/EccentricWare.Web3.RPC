using EccentricWare.Web3.RPC.Buffers;
using EccentricWare.Web3.RPC.Diagnostics;
using EccentricWare.Web3.RPC.Methods;
using EccentricWare.Web3.RPC.Writing;

namespace EccentricWare.Web3.RPC.Parsing;

/// <summary>
/// Emits the parse events of §13.4 (1001 to 1006 and 2001) once a payload's outcome is known, never per token (§6.1).
/// Each event fires at most once per subject: 1001, 1004, 1005 and 1006 once per payload; 1002, 1003 and 2001 once per
/// message, with its index. 1004 closes every payload that returns a status, ingest failures included (§13.4 "after every
/// parse"), so counting 1004 counts those payloads; see the remarks for parses that end in an exception. Every event is built only after the hub says it is enabled, so a hub with no sink costs one
/// mask test per event id (§5.7).
/// </summary>
/// <remarks>
/// <para>
/// Order: for each message in index order, 2001, 1002 and 1003; then 1006, 1001 and 1004. An unlisted method name goes
/// to the hub only when <see cref="RpcEventHub.IncludeUnlistedMethodNames"/> is on, and the hub escapes and truncates
/// it (§13.5).
/// </para>
/// <para>
/// <b>Method names.</b> 2001 fires only for a message whose method was decoded, which means a successful message: a
/// failed message exposes no method (see <see cref="RpcRequestWalk"/>). So 1002 never carries a method name or id, and
/// neither does 1003 for a failed message: the recorded method of a failed message may be a decoy that a node would
/// not run (a duplicate or fold-variant member, F10), and naming it would mislead whoever reads the log.
/// </para>
/// <para>
/// <b>1006</b> fires once per payload whenever memory was refused, even if the reported statuses hide it. An ingest
/// refusal is the payload status itself (<c>ResourceExhausted</c>), which nothing outranks. A refusal in the walk
/// (duplicate sets, arena, batch id check) sets <see cref="EnvelopeState.BudgetRefused"/>. A walk-level
/// <c>ResourceExhausted</c> gives a payload-level event. Otherwise the event carries <c>ArenaExhausted</c>, the
/// first message whose walk was refused (-1 when none is left in the envelope, for example after
/// <c>TrailingContent</c>) and the number of such messages, even when a lower status such as <c>DuplicateMember</c>
/// is what the message reports.
/// </para>
/// <para>
/// A parse that ends in an exception before its outcome is known emits nothing: the caller's cancellation of
/// <c>ParseRequestAsync</c>, a body stream that throws anything other than <see cref="IOException"/>,
/// <see cref="InvalidDataException"/>, an <see cref="AggregateException"/> of only those, or
/// <see cref="OperationCanceledException"/>, or a faulting clock, pool or library bug during ingest or the walk. No
/// <see cref="RpcParseStatus"/> describes those outcomes, and the caller already sees the exception, so "every payload"
/// above means every parse that reaches a status. The one exception to the rule: a supplied pool whose <c>Return</c>
/// throws while a state with no envelope (an ingest failure, <c>PayloadEmpty</c>, a walk's <c>ResourceExhausted</c>) goes
/// back surfaces after the events.
/// </para>
/// </remarks>
internal static class RpcParseEvents
{
    /// <summary>Whether the parse needs a duration: only events 1001 and 1004 carry one.</summary>
    /// <param name="hub">The hub.</param>
    /// <returns><see langword="true"/> when either event is enabled.</returns>
    internal static bool WantsDuration(RpcEventHub hub) =>
        hub.IsEnabled(RpcEventId.PayloadParsed, out _) || hub.IsEnabled(RpcEventId.PayloadRejected, out _);

    /// <summary>Emits the events for a walked payload.</summary>
    /// <param name="hub">The hub.</param>
    /// <param name="state">The walked state, before its handle is published.</param>
    /// <param name="error">The walk's result.</param>
    /// <param name="duration">The walk's duration, or zero when <see cref="WantsDuration"/> was false.</param>
    internal static void Parsed(RpcEventHub hub, EnvelopeState state, RpcParseError error, TimeSpan duration)
    {
        bool unlisted = hub.IsEnabled(RpcEventId.UnlistedMethod, out RpcEventLevel unlistedLevel);
        bool rejected = hub.IsEnabled(RpcEventId.MessageRejected, out RpcEventLevel rejectedLevel);
        bool suspicious = hub.IsEnabled(RpcEventId.SuspiciousInput, out RpcEventLevel suspiciousLevel);
        bool resources = hub.IsEnabled(RpcEventId.ResourceExhausted, out RpcEventLevel resourcesLevel);
        int count = state.MessageCount;
        if (unlisted || rejected || suspicious)
        {
            for (int i = 0; i < count; i++)
            {
                RpcMessage message = state.GetMessageRef(i);
                // 2001 only for a decoded method: a failed message exposes none (no lookup ran), and a NotAnObject
                // item or a message with no method has nothing to classify.
                if (unlisted && !message.MethodRange.IsEmpty && (message.MethodFlags & RpcMethodFlags.Unlisted) != 0)
                {
                    hub.Publish(new RpcEvent(RpcEventId.UnlistedMethod, unlistedLevel, RpcEventCategory.Classification)
                    {
                        ExchangeId = state.ExchangeId,
                        ConnectionId = state.ConnectionId,
                        MessageIndex = i,
                        MethodId = message.MethodId,
                        MethodName = MethodName(hub, state, in message),
                        Flags = message.Flags,
                    });
                }

                if (rejected && message.Status != RpcMessageStatus.Success)
                {
                    hub.Publish(new RpcEvent(RpcEventId.MessageRejected, rejectedLevel, RpcEventCategory.Parse)
                    {
                        ExchangeId = state.ExchangeId,
                        ConnectionId = state.ConnectionId,
                        MessageIndex = i,
                        MethodId = message.MethodId,
                        MethodName = MethodName(hub, state, in message),
                        Status = (int)message.Status,
                        StatusKind = RpcStatusKind.Message,
                        ErrorCode = RpcErrorMapping.GetCode(message.Status, state.IsMessageErrorInMemberName(i)),
                        Flags = message.Flags,
                    });
                }

                if (suspicious && (message.Flags & RpcFlagSets.Suspicious) != 0)
                {
                    hub.Publish(new RpcEvent(RpcEventId.SuspiciousInput, suspiciousLevel, RpcEventCategory.Parse)
                    {
                        ExchangeId = state.ExchangeId,
                        ConnectionId = state.ConnectionId,
                        MessageIndex = i,
                        MethodId = message.MethodId,
                        MethodName = MethodName(hub, state, in message),
                        Flags = message.Flags,
                    });
                }
            }
        }

        // From the state's refusal record, not the statuses: a message reports its lowest status and a payload-level
        // failure can clear the messages, and either would hide the refusal (§13.4).
        long bytes = state.PayloadLength;
        if (resources && error.Status == RpcParseStatus.ResourceExhausted)
        {
            PublishResources(hub, resourcesLevel, state.ExchangeId, state.ConnectionId, error.Status, bytes);
        }
        else if (resources && state.BudgetRefused)
        {
            hub.Publish(new RpcEvent(RpcEventId.ResourceExhausted, resourcesLevel, RpcEventCategory.Resources)
            {
                ExchangeId = state.ExchangeId,
                ConnectionId = state.ConnectionId,
                MessageIndex = state.FirstBudgetRefusedMessage,
                Status = (int)RpcMessageStatus.ArenaExhausted,
                StatusKind = RpcStatusKind.Message,
                ErrorCode = RpcErrorMapping.GetCode(RpcMessageStatus.ArenaExhausted, inMemberName: false),
                Bytes = bytes,
                Count = state.BudgetRefusedMessages,
            });
        }

        if (error.Status != RpcParseStatus.Success && hub.IsEnabled(RpcEventId.PayloadRejected, out RpcEventLevel level))
        {
            PublishRejected(hub, level, state.ExchangeId, state.ConnectionId, error.Status, bytes, count, duration);
        }

        if (hub.IsEnabled(RpcEventId.PayloadParsed, out level))
        {
            hub.Publish(new RpcEvent(RpcEventId.PayloadParsed, level, RpcEventCategory.Parse)
            {
                ExchangeId = state.ExchangeId,
                ConnectionId = state.ConnectionId,
                MessageIndex = -1,
                Status = (int)error.Status,
                StatusKind = RpcStatusKind.Parse,
                Bytes = bytes,
                Count = count,
                Duration = duration,
            });
        }
    }

    /// <summary>Emits the events for an ingest failure (no envelope): 1005 or 1006 when they apply, then 1001 and 1004.</summary>
    /// <param name="hub">The hub.</param>
    /// <param name="context">The parse context, with its exchange id allocated.</param>
    /// <param name="status">The ingest status.</param>
    /// <param name="bytes">The payload's length when known, otherwise the bytes read before the failure.</param>
    internal static void IngestFailed(RpcEventHub hub, in RpcParseContext context, RpcParseStatus status, long bytes)
    {
        if (status == RpcParseStatus.PayloadTimeout && hub.IsEnabled(RpcEventId.IngestTimeout, out RpcEventLevel level))
        {
            hub.Publish(new RpcEvent(RpcEventId.IngestTimeout, level, RpcEventCategory.Ingest)
            {
                ExchangeId = context.ExchangeId,
                ConnectionId = context.ConnectionId,
                MessageIndex = -1,
                Status = (int)status,
                StatusKind = RpcStatusKind.Parse,
                ErrorCode = RpcErrorMapping.GetCode(status),
                HttpStatus = RpcErrorMapping.GetHttpStatus(status),
                Bytes = bytes,
            });
        }

        if (status == RpcParseStatus.ResourceExhausted && hub.IsEnabled(RpcEventId.ResourceExhausted, out level))
        {
            PublishResources(hub, level, context.ExchangeId, context.ConnectionId, status, bytes);
        }

        if (hub.IsEnabled(RpcEventId.PayloadRejected, out level))
        {
            PublishRejected(hub, level, context.ExchangeId, context.ConnectionId, status, bytes, count: 0, duration: default);
        }

        if (hub.IsEnabled(RpcEventId.PayloadParsed, out level))
        {
            hub.Publish(new RpcEvent(RpcEventId.PayloadParsed, level, RpcEventCategory.Parse)
            {
                ExchangeId = context.ExchangeId,
                ConnectionId = context.ConnectionId,
                MessageIndex = -1,
                Status = (int)status,
                StatusKind = RpcStatusKind.Parse,
                Bytes = bytes,
            });
        }
    }

    private static void PublishResources(RpcEventHub hub, RpcEventLevel level, long exchangeId, long connectionId, RpcParseStatus status, long bytes) =>
        hub.Publish(new RpcEvent(RpcEventId.ResourceExhausted, level, RpcEventCategory.Resources)
        {
            ExchangeId = exchangeId,
            ConnectionId = connectionId,
            MessageIndex = -1,
            Status = (int)status,
            StatusKind = RpcStatusKind.Parse,
            ErrorCode = RpcErrorMapping.GetCode(status),
            HttpStatus = RpcErrorMapping.GetHttpStatus(status),
            Bytes = bytes,
        });

    private static void PublishRejected(
        RpcEventHub hub, RpcEventLevel level, long exchangeId, long connectionId, RpcParseStatus status, long bytes, int count, TimeSpan duration) =>
        hub.Publish(new RpcEvent(RpcEventId.PayloadRejected, level, RpcEventCategory.Ingest)
        {
            ExchangeId = exchangeId,
            ConnectionId = connectionId,
            MessageIndex = -1,
            Status = (int)status,
            StatusKind = RpcStatusKind.Parse,
            ErrorCode = RpcErrorMapping.GetCode(status),
            HttpStatus = RpcErrorMapping.GetHttpStatus(status),
            Bytes = bytes,
            Count = count,
            Duration = duration,
        });

    // §13.5: an unlisted name reaches the hub only when the hub would show it; the hub escapes and truncates it.
    // shortcut: a registered method's event carries no name, add the registry's canonical name when P2 fills the registry.
    private static ReadOnlySpan<byte> MethodName(RpcEventHub hub, EnvelopeState state, in RpcMessage message) =>
        message.MethodId == RpcMethodId.None && hub.IncludeUnlistedMethodNames && state.TryResolve(message.MethodRange, out ReadOnlySpan<byte> name)
            ? name
            : default;
}
