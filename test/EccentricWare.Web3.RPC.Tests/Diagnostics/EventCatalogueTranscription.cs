namespace EccentricWare.Web3.RPC.Tests.Diagnostics;

// Spec §13.4 table rows (design-spec.md L1574-1610), copied verbatim. RpcEventCatalogueTests parses them;
// expectations never come from the library.
internal static class EventCatalogueTranscription
{
    public const string Rows = """
| 1001 | `PayloadRejected` | Warning | Ingest | Envelope status ≠ `Success` |
| 1002 | `MessageRejected` | Information | Parse | Message status ≠ `Success` |
| 1003 | `SuspiciousInput` | Warning | Parse | A message carries any flag in `RpcFlagSets.Suspicious` |
| 1004 | `PayloadParsed` | Debug | Parse | After every parse: message count, bytes, duration |
| 1005 | `IngestTimeout` | Warning | Ingest | `PayloadTimeout` |
| 1006 | `ResourceExhausted` | Warning | Resources | Budget refusal (`ResourceExhausted`, `ArenaExhausted`) |
| 2001 | `UnlistedMethod` | Information | Classification | A message matched no descriptor (`Unlisted`) |
| 2002 | `MethodFoldVariant` | Warning | Classification | Fold-variant method name |
| 2003 | `UndecidedMessage` | Warning | Disposition | Undecided at merge time |
| 3001 | `RequestSent` | Debug | Transport | Upstream send started |
| 3002 | `ResponseReceived` | Debug | Transport | Upstream response parsed: status, bytes, duration |
| 3003 | `TransportFailed` | Error | Transport | Any non-`Success` transport status other than the ones below |
| 3004 | `UpstreamTimeout` | Warning | Transport | `Timeout` |
| 3005 | `ResponseTooLarge` | Warning | Transport | `ResponseTooLarge` |
| 3006 | `HttpStatusError` | Warning | Transport | Non-2xx |
| 4001 | `CorrelationFailed` | Error | Correlation | `Mismatch`, `Ambiguous`, `UnexpectedBody`, `RegistryMismatch` |
| 4002 | `UpstreamBatchRejected` | Warning | Correlation | Whole-batch rejection (F19) |
| 4003 | `UpstreamTruncated` | Warning | Correlation | -32002 or -32003 cut-off (F19) |
| 4004 | `LateResponse` | Information | Correlation | WebSocket response for a cancelled or timed-out call |
| 4005 | `ForwardFailed` | Warning | Correlation | Merger substituted an error for a forwarded message |
| 5001 | `WebSocketConnected` | Information | WebSocket | |
| 5002 | `WebSocketClosed` | Information / Warning | WebSocket | Close code and reason (Warning if abnormal) |
| 5003 | `WebSocketReconnecting` | Warning | WebSocket | Attempt number and delay |
| 5004 | `MessageTooLarge` | Warning | WebSocket | Close 1009 |
| 5005 | `BackpressureOverflow` | Warning | WebSocket | Queue overflow (inbound or outbound) |
| 5006 | `SubscriptionCreated` | Debug | Subscription | |
| 5007 | `SubscriptionLost` | Warning | Subscription | Reconnect or upstream error |
| 5008 | `NotificationDropped` | Information | Subscription | Backpressure or interceptor drop |
| 5009 | `UnknownSubscription` | Warning | Subscription | Notification for an unregistered id |
| 5010 | `UnattributedError` | Warning | WebSocket | Upstream error frame with `id: null` |
| 5011 | `CallOutcomeUnknown` | Warning | WebSocket | Sent call failed by disconnect (`OutcomeUnknown`) |
| 6001 | `InterceptorFaulted` | Error | Pipeline | Exception attached |
| 6002 | `InterceptorTimedOut` | Warning | Pipeline | |
| 6003 | `MessageRejectedByInterceptor` | Information | Pipeline | Disposition changed to `Reject` |
| 6004 | `ResponseMutated` | Debug | Pipeline | Response action other than `Continue` |
| 9001 | `EventsSuppressed` | Warning | Diagnostics | Rate-limit summary |
| 9002 | `EventSinkFaulted` | Error | Diagnostics | Sink exception |
""";
}
