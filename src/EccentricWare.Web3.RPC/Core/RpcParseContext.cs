namespace EccentricWare.Web3.RPC;

/// <summary>Facts about a payload that the parser cannot read from its bytes.</summary>
/// <param name="Protocol">The payload's protocol. Required: the parser rejects <see cref="RpcProtocol.Unknown"/> and never infers one.</param>
/// <param name="Transport">The transport the payload arrived on. It decides <see cref="RpcMessageFlags.WebSocketOnlyOverHttp"/>.</param>
/// <param name="ExchangeId">The exchange id for events. 0 asks the parser to allocate one.</param>
/// <param name="ConnectionId">The WebSocket connection id, or 0.</param>
public readonly record struct RpcParseContext(RpcProtocol Protocol, RpcTransportKind Transport, long ExchangeId = 0, long ConnectionId = 0);
