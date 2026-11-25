namespace EccentricWare.Web3.RPC.Diagnostics;

/// <summary>
/// The area an event comes from. Each value is a single bit, so the hub can combine categories into an enabled mask.
/// Consumer events use <see cref="Consumer"/>.
/// </summary>
public enum RpcEventCategory : ushort
{
    /// <summary>No category.</summary>
    None = 0,

    /// <summary>Reading payloads.</summary>
    Ingest = 1 << 0,

    /// <summary>Parsing and validation.</summary>
    Parse = 1 << 1,

    /// <summary>Method classification.</summary>
    Classification = 1 << 2,

    /// <summary>Dispositions.</summary>
    Disposition = 1 << 3,

    /// <summary>Transports.</summary>
    Transport = 1 << 4,

    /// <summary>Response correlation.</summary>
    Correlation = 1 << 5,

    /// <summary>WebSocket connections.</summary>
    WebSocket = 1 << 6,

    /// <summary>Subscriptions.</summary>
    Subscription = 1 << 7,

    /// <summary>The interception pipeline.</summary>
    Pipeline = 1 << 8,

    /// <summary>Pools and budgets.</summary>
    Resources = 1 << 9,

    /// <summary>The event system itself, such as faulted sinks or suppressed events.</summary>
    Diagnostics = 1 << 10,

    /// <summary>Events a consumer emits, with ids of 60000 or more.</summary>
    Consumer = 1 << 15,
}
