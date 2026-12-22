namespace EccentricWare.Web3.RPC.Transport.WebSockets;

/// <summary>What a WebSocket connection does when its outbound queue overflows (§14.3).</summary>
public enum RpcBackpressurePolicy : byte
{
    /// <summary>Close the connection with code 1013 (try again later).</summary>
    Disconnect = 0,

    /// <summary>End the slowest subscriptions with <c>SubscriptionLost</c>, so clients never see silent gaps.</summary>
    TerminateSubscription = 1,

    /// <summary>Drop notifications. This leaves gaps, such as lost <c>removed: true</c> log events.</summary>
    DropNotifications = 2,
}
