namespace EccentricWare.Web3.RPC.Diagnostics;

/// <summary>Names the enum that an event's numeric status belongs to.</summary>
public enum RpcStatusKind : byte
{
    /// <summary>The event carries no status.</summary>
    None = 0,

    /// <summary>An <see cref="RpcParseStatus"/>.</summary>
    Parse = 1,

    /// <summary>An <see cref="RpcMessageStatus"/>.</summary>
    Message = 2,

    /// <summary>An <see cref="EccentricWare.Web3.RPC.Transport.RpcTransportStatus"/>.</summary>
    Transport = 3,

    /// <summary>An <see cref="EccentricWare.Web3.RPC.Correlation.RpcCorrelationStatus"/>.</summary>
    Correlation = 4,

    /// <summary>A WebSocket close status code.</summary>
    WebSocketClose = 5,

    /// <summary>An <see cref="EccentricWare.Web3.RPC.Evm.Results.EvmViewStatus"/>.</summary>
    View = 6,
}
