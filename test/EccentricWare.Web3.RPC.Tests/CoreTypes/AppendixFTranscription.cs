namespace EccentricWare.Web3.RPC.Tests.CoreTypes;

// Transcribes the Appendix F code block of the design specification (docs/design-spec.md) as of Draft 0.6, whose
// Appendix F is byte-identical to Draft 0.5 with its amendments (for example PayloadAborted = 7). Later drafts add
// members for phases the library has not reached (for example RpcFactStatus.LimitExceeded and RpcDrainStatus), so
// this copy stays at the implemented scope. The enum tests compare the library against this text, so a typo in the
// library cannot confirm itself. When the specification changes, this copy is checked against the new Appendix F for
// drift and updated to match.
internal static class AppendixFTranscription
{
    public const string Source = """
        public enum RpcProtocol : byte { Unknown = 0, Evm = 1, Solana = 2 }
        public enum RpcDirection : byte { ClientToServer = 1, ServerToClient = 2 }
        public enum RpcTransportKind : byte { None = 0, Http = 1, WebSocket = 2 }
        public enum RpcMessageKind : byte { Invalid = 0, Request = 1, Notification = 2, Response = 3, ErrorResponse = 4, ServerNotification = 5 }
        public enum RpcIdKind : byte { None = 0, Null = 1, Integer = 2, Number = 3, String = 4 }
        public enum RpcValueKind : byte { None = 0, Params = 1, Result = 2, Error = 3 }
        public enum RpcParamsShape : byte { Absent = 0, Null = 1, Array = 2, Object = 3, Scalar = 4 }
        public enum RpcTokenKind : byte { None = 0, String = 1, Number = 2, True = 3, False = 4, Null = 5, Object = 6, Array = 7 }

        public enum RpcParseStatus : byte
        {
            Success = 0,
            PayloadEmpty = 1, PayloadTooLarge = 2, PayloadTooLong = 3, PayloadTruncated = 4, PayloadTimeout = 5, ResourceExhausted = 6, PayloadAborted = 7,
            BomNotAllowed = 10, InvalidUtf8 = 11, InvalidJson = 12, DepthExceeded = 13,
            InvalidRoot = 20, EmptyBatch = 21, BatchTooLarge = 22, TrailingContent = 23,
            InvalidItem = 30, MixedBatch = 31, DuplicateId = 32,
        }

        public enum RpcMessageStatus : byte
        {
            Success = 0,
            NotAnObject = 1, TooManyMembers = 2, KeyTooLong = 3, InvalidEscape = 4, DuplicateMember = 5, FoldedMemberName = 6,
            UnknownMember = 7, MissingJsonRpc = 8, InvalidJsonRpc = 9,
            InvalidId = 10, IdTooLong = 11, NullId = 12, IdNotIntegral = 13,
            MissingMethod = 14, InvalidMethod = 15, MethodTooLong = 16, MethodNotAscii = 17, MethodEscaped = 18, MethodFoldVariant = 19,
            InvalidParamsShape = 20, ParamsLimitExceeded = 21, TooFewParams = 22, TooManyParams = 23,
            DuplicateKey = 24, FoldVariantKey = 25, UnknownKey = 26, EscapedValue = 27, InvalidValue = 28, InputDataMismatch = 29,
            NestedLimitExceeded = 30, TooManyFields = 31, ArenaExhausted = 32, ForbiddenMember = 33, NonAsciiKey = 34,
            InvalidResponseShape = 40, InvalidErrorObject = 41, UnexpectedServerNotification = 42,
        }

        [Flags] public enum RpcEnvelopeFlags : uint { None = 0, BomStripped = 1, Borrowed = 2, Rewritten = 4, ContentTypeUnexpected = 8 }

        [Flags] public enum RpcMessageFlags : ulong
        {
            None = 0,
            Notification = 1UL << 0, JsonRpcMissing = 1UL << 1, UnknownMembers = 1UL << 2, MethodEscaped = 1UL << 3,
            MethodFoldVariant = 1UL << 4, MethodNotAscii = 1UL << 5, ParamsNull = 1UL << 6, ParamsNotExtracted = 1UL << 7,
            ExtraParams = 1UL << 8, OpaqueParams = 1UL << 9, UnknownKeys = 1UL << 10, KeyFoldVariant = 1UL << 11,
            EscapedValue = 1UL << 12, GrammarLenient = 1UL << 13, HexPrefixUpper = 1UL << 14, InputDataBothPresent = 1UL << 15,
            IdNull = 1UL << 16, IdNotIntegral = 1UL << 17, DuplicateIdInBatch = 1UL << 18, DeferredExtraction = 1UL << 19,
            ToNull = 1UL << 20, WebSocketOnlyOverHttp = 1UL << 21, TypedDataPresent = 1UL << 22, TypedDataLegacy = 1UL << 23,
            TypedDataExtraMessageFields = 1UL << 24, TypedDataImpreciseNumber = 1UL << 25, JsonRpcInvalid = 1UL << 26,
            MissingParams = 1UL << 27, ParamsScalar = 1UL << 28, TypedDataChainIdString = 1UL << 29, TypedDataNoChainId = 1UL << 30,
            TypedDataNoVerifyingContract = 1UL << 31,
            UpstreamTruncated = 1UL << 32, ResultOrErrorNull = 1UL << 33, UpstreamBatchRejected = 1UL << 34, Mutated = 1UL << 35,
            LocallyAnswered = 1UL << 36, TypedDataDomainPrimary = 1UL << 37, CustomTracer = 1UL << 38, TraceTimeoutOverride = 1UL << 39,
            AuthorizationAnyChain = 1UL << 40, TenantBoundId = 1UL << 41, OpaqueFoldDuplicate = 1UL << 42, ErrorCodeInvalid = 1UL << 43,
            ErrorMessageMissing = 1UL << 44, DuplicateKeysInResult = 1UL << 45, ServerNotificationOverHttp = 1UL << 46,
        }

        // Flag definitions that are not self-explanatory:
        // GrammarLenient  – Permissive accepted a value that failed its grammar (the fact is Invalid).
        // TypedDataPresent – the message has a TypedData param (set even when parsing it failed).
        // MissingParams / ParamsScalar / JsonRpcInvalid – Permissive tolerated the deviation named.

        public enum RpcIntent : byte
        {
            Unknown = 0, Metadata = 1, NetworkInfo = 2, ReadState = 3, QueryBlocks = 4, QueryTransactions = 5, QueryReceipts = 6,
            QueryLogs = 7, FeeEstimate = 8, Simulate = 9, Subscribe = 10, Unsubscribe = 11, ManageFilters = 12,
            SubmitTransaction = 13, Sign = 14, AccountManagement = 15, Mempool = 16, Trace = 17, NodeAdmin = 18,
            NodeMaintenance = 19, Mining = 20, ConsensusEngine = 21, Wallet = 22, ServerPush = 23,
        }
        public enum RpcCost : byte { Low = 1, Medium = 2, High = 3, Unbounded = 4 }
        public enum RpcRiskLevel : byte { Low = 1, Medium = 2, High = 3, Critical = 4 }

        [Flags] public enum RpcMethodFlags : uint
        {
            None = 0, Mutating = 1 << 0, SubmitsTransaction = 1 << 1, UsesNodeKeys = 1 << 2, Signing = 1 << 3,
            MayContainSecrets = 1 << 4, Privileged = 1 << 5, PrivacySensitive = 1 << 6, FileSystemAccess = 1 << 7,
            Stateful = 1 << 8, RequiresWebSocket = 1 << 9, Idempotent = 1 << 10, Simulation = 1 << 11,
            Deprecated = 1 << 12, NonStandard = 1 << 13, WalletOnly = 1 << 14, ProviderExtension = 1 << 15, Unlisted = 1 << 16,
        }

        public enum RpcParamKind : byte
        {
            Opaque = 0, Address = 1, Quantity64 = 2, Quantity256 = 3, QuantityOrDecimal = 4, JsonUInt = 5, JsonInt = 6,
            Data = 7, Hash32 = 8, StorageSlot = 9, Bool = 10, String = 11, Secret = 12, BlockTag = 13, BlockId = 14,
            StorageSlotArray = 15, Hash32Array = 16, FloatArray = 17, TraceTypes = 18,
            CallObject = 19, FilterObject = 20, StateOverride = 21, BlockOverrides = 22, SimulatePayload = 23, StorageValuesRequest = 24,
            RawTransaction = 25, TypedData = 26, SubscriptionKind = 27, SubscriptionOptions = 28, SubscriptionId = 29, FilterId = 30,
            TraceConfig = 31, TraceCallConfig = 32, SubscriptionNotification = 33,
            // 200..239 reserved for Solana
        }

        public enum RpcResultSchemaKind : byte
        {
            Opaque = 0, Null = 1, Bool = 2, String = 3, Quantity = 4, Data = 5, Hash = 6, Address = 7,
            AddressArray = 8, DataArray = 9, HashArray = 10, Block = 11, Header = 12, Transaction = 13, TransactionArray = 14,
            Receipt = 15, ReceiptArray = 16, Log = 17, LogArray = 18, HashOrLogArray = 19, FeeHistory = 20, AccountProof = 21,
            SyncStatus = 22, AccessListResult = 23, SimulateResult = 24, Trace = 25, FilterId = 26, SubscriptionId = 27, StringArray = 28,
        }

        public enum RpcFactStatus : byte { NotComputed = 0, Present = 1, Absent = 2, Null = 3, Invalid = 4, NotApplicable = 5 }
        public enum RpcFactKind : byte { None = 0, Address = 1, UInt256 = 2, Hash32 = 3, Selector = 4, UInt64 = 5, ArenaRange = 6 }
        public enum RpcDisposition : byte { Undecided = 0, Forward = 1, Reject = 2, RespondLocally = 3, Drop = 4 }
        public enum RpcResponseAction : byte { Continue = 0, ReplaceResult = 1, ReplaceError = 2, DropNotification = 3 }
        public enum RpcWriteStatus : byte { Success = 0, ResourceExhausted = 1, InvalidState = 2, InvalidArgument = 3, NotCanonicalisable = 4 }
        public enum ForwardBody : byte { ProfileDefault = 0, Raw = 1, Canonical = 2 }
        public enum ForwardIdMode : byte { Rewrite = 0, Preserve = 1 }
        public enum UpstreamErrorPolicy : byte { Sanitise = 0, PassThrough = 1, Replace = 2 }
        public enum RpcInterceptorFailurePolicy : byte { FailClosed = 0, Ignore = 1 }
        public enum RpcBackpressurePolicy : byte { Disconnect = 0, TerminateSubscription = 1, DropNotifications = 2 }
        public enum RpcDialect : byte { Unknown = 0, Geth = 1, Nethermind = 2, Reth = 3, Erigon = 4, Besu = 5 }
        public enum EvmTypedDataStatus : byte { Success = 0, NotApplicable = 1, InvalidDocument = 2, InvalidTypes = 3, InvalidDomain = 4, InvalidMessage = 5, LimitExceeded = 6, Legacy = 7 }
        public enum EvmEnumeratorStatus : byte { Success = 0, Ended = 1, InvalidElement = 2 }
        public enum EvmTypedDataKind : byte
        {
            Unrecognised = 0, Erc2612Permit = 1, DaiPermit = 2, Permit2Single = 3, Permit2Batch = 4, Permit2TransferFrom = 5,
            Permit2BatchTransferFrom = 6, Permit2WitnessTransferFrom = 7, Permit2BatchWitnessTransferFrom = 8,
        }

        public enum RpcCorrelationStatus : byte
        {
            Success = 0, NotApplicable = 1, Mismatch = 2, Ambiguous = 3, UnexpectedBody = 4, ShapeMismatch = 5,
            UpstreamBatchRejected = 6, RegistryMismatch = 7,
        }

        public enum RpcTransportStatus : byte
        {
            Success = 0, Cancelled = 1, Timeout = 2, ConnectFailed = 3, TlsFailed = 4, AuthenticationFailed = 5,
            HttpStatusError = 6, ResponseTooLarge = 7, ResponseTruncated = 8, InvalidResponse = 9, CorrelationFailed = 10,
            UnexpectedBody = 11, ConnectionClosed = 12, Backpressure = 13, ResourceExhausted = 14, InterceptorFailed = 15,
            OutcomeUnknown = 16, NotSupported = 17, InvalidState = 18,
        }

        public enum EvmViewStatus : byte { Success = 0, Null = 1, WrongKind = 2, InvalidShape = 3, DuplicateKey = 4, InvalidValue = 5, DepthExceeded = 6 }
        public enum EvmRawTransactionStatus : byte
        {
            Success = 0, NotApplicable = 1, InvalidHex = 2, UnsupportedType = 3, MalformedWrapper = 4, SidecarMismatch = 5,
            MalformedTransaction = 6, ArenaExhausted = 7,
        }
        public enum EvmSigningHashStatus : byte { Success = 0, NotDecoded = 1, UnsupportedType = 2, InvalidSignature = 3, ArenaExhausted = 4 }

        public enum RpcEventLevel : byte { Trace = 0, Debug = 1, Information = 2, Warning = 3, Error = 4, Critical = 5 }
        public enum RpcEventCategory : ushort
        {
            None = 0, Ingest = 1 << 0, Parse = 1 << 1, Classification = 1 << 2, Disposition = 1 << 3, Transport = 1 << 4,
            Correlation = 1 << 5, WebSocket = 1 << 6, Subscription = 1 << 7, Pipeline = 1 << 8, Resources = 1 << 9,
            Diagnostics = 1 << 10, Consumer = 1 << 15,
        }
        public enum RpcStatusKind : byte { None = 0, Parse = 1, Message = 2, Transport = 3, Correlation = 4, WebSocketClose = 5, View = 6 }
        """;
}
