namespace EccentricWare.Web3.RPC.Methods;

/// <summary>Protocol-neutral metadata for one subscription kind (§9.13).</summary>
/// <param name="Namespace">The method namespace, such as <c>eth</c>.</param>
/// <param name="Kind">The subscription kind, such as <c>newHeads</c>.</param>
/// <param name="SubscribeMethod">The method that opens the subscription, such as <c>eth_subscribe</c>.</param>
/// <param name="UnsubscribeMethod">The method that closes it, such as <c>eth_unsubscribe</c>.</param>
/// <param name="NotificationMethod">The method name of the notifications the node pushes, such as <c>eth_subscription</c>.</param>
/// <param name="Options">The parameters the subscribe call takes after the kind.</param>
/// <param name="NotificationResult">The expected <c>result</c> inside each notification.</param>
public sealed record RpcSubscriptionInfo(
    string Namespace,
    string Kind,
    string SubscribeMethod,
    string UnsubscribeMethod,
    string NotificationMethod,
    RpcParamSchema Options,
    RpcResultSchema NotificationResult);
