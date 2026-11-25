namespace EccentricWare.Web3.RPC.Transport;

/// <summary>The result of a transport send.</summary>
public enum RpcTransportStatus : byte
{
    /// <summary>The exchange completed.</summary>
    Success = 0,

    /// <summary>The caller cancelled the send.</summary>
    Cancelled = 1,

    /// <summary>The send exceeded its deadline.</summary>
    Timeout = 2,

    /// <summary>The connection could not be opened.</summary>
    ConnectFailed = 3,

    /// <summary>The TLS handshake failed.</summary>
    TlsFailed = 4,

    /// <summary>The node refused the credentials.</summary>
    AuthenticationFailed = 5,

    /// <summary>The node answered with an HTTP error status.</summary>
    HttpStatusError = 6,

    /// <summary>The response exceeded the payload limit.</summary>
    ResponseTooLarge = 7,

    /// <summary>The response ended early.</summary>
    ResponseTruncated = 8,

    /// <summary>The response failed parsing or validation.</summary>
    InvalidResponse = 9,

    /// <summary>The response could not be matched to the request.</summary>
    CorrelationFailed = 10,

    /// <summary>A body arrived where none was expected.</summary>
    UnexpectedBody = 11,

    /// <summary>The connection closed before the send.</summary>
    ConnectionClosed = 12,

    /// <summary>Too many calls are pending on the connection.</summary>
    Backpressure = 13,

    /// <summary>The buffer pool refused a rent because the outstanding-bytes budget is spent.</summary>
    ResourceExhausted = 14,

    /// <summary>A transport middleware threw.</summary>
    InterceptorFailed = 15,

    /// <summary>The connection dropped after the send, so the node may have executed the call. Retry only idempotent methods.</summary>
    OutcomeUnknown = 16,

    /// <summary>The transport does not support the operation.</summary>
    NotSupported = 17,

    /// <summary>The call does not fit the transport's current state.</summary>
    InvalidState = 18,
}
