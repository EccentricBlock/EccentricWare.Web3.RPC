namespace EccentricWare.Web3.RPC;

/// <summary>The JSON-RPC role of one message.</summary>
public enum RpcMessageKind : byte
{
    /// <summary>The message failed validation and has no role.</summary>
    Invalid = 0,

    /// <summary>A request with an <c>id</c>.</summary>
    Request = 1,

    /// <summary>A valid request with no <c>id</c>. JSON-RPC 2.0 forbids a reply to it.</summary>
    Notification = 2,

    /// <summary>A response carrying <c>result</c>.</summary>
    Response = 3,

    /// <summary>A response carrying <c>error</c>.</summary>
    ErrorResponse = 4,

    /// <summary>A notification a node pushes to a client, such as a subscription event.</summary>
    ServerNotification = 5,
}
