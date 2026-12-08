namespace EccentricWare.Web3.RPC.Writing;

/// <summary>
/// Named JSON-RPC error codes (§11.8). Codes other than <see cref="ExecutionReverted"/> and the JSON-RPC 2.0 codes
/// carry no portable meaning across nodes.
/// </summary>
public enum RpcErrorCode
{
    /// <summary>-32700: the payload is not valid JSON (JSON-RPC 2.0).</summary>
    ParseError = -32700,

    /// <summary>-32600: the payload is not a valid request (JSON-RPC 2.0).</summary>
    InvalidRequest = -32600,

    /// <summary>-32601: the method does not exist (JSON-RPC 2.0).</summary>
    MethodNotFound = -32601,

    /// <summary>-32602: the parameters are invalid (JSON-RPC 2.0).</summary>
    InvalidParams = -32602,

    /// <summary>-32603: an internal error (JSON-RPC 2.0).</summary>
    InternalError = -32603,

    /// <summary>-32000: invalid input (EIP-1474). geth uses it as a generic server error.</summary>
    InvalidInput = -32000,

    /// <summary>-32001: the resource was not found (EIP-1474).</summary>
    ResourceNotFound = -32001,

    /// <summary>-32002: the resource is unavailable (EIP-1474). geth uses it for timeouts.</summary>
    ResourceUnavailable = -32002,

    /// <summary>-32003: the transaction was rejected (EIP-1474). geth uses it for oversized responses.</summary>
    TransactionRejected = -32003,

    /// <summary>-32004: the method is not supported (EIP-1474).</summary>
    MethodNotSupported = -32004,

    /// <summary>-32005: a limit was exceeded (EIP-1474).</summary>
    LimitExceeded = -32005,

    /// <summary>-32006: the JSON-RPC version is not supported (EIP-1474).</summary>
    JsonRpcVersionNotSupported = -32006,

    /// <summary>3: execution reverted (geth). <c>data</c> holds the revert bytes in hex.</summary>
    ExecutionReverted = 3,

    /// <summary>4: <c>eth_sendRawTransactionSync</c> timed out (geth). <c>data</c> holds the transaction hash.</summary>
    SyncTimeout = 4,
}
