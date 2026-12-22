namespace EccentricWare.Web3.RPC;

/// <summary>The transport a payload arrived on. HTTP payloads that use WebSocket-only methods get <see cref="RpcMessageFlags.WebSocketOnlyOverHttp"/>.</summary>
public enum RpcTransportKind : byte
{
    /// <summary>No transport, for example a payload read from a file.</summary>
    None = 0,

    /// <summary>HTTP.</summary>
    Http = 1,

    /// <summary>WebSocket.</summary>
    WebSocket = 2,
}
