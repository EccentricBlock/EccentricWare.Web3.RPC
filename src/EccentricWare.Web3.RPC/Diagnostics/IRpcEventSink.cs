namespace EccentricWare.Web3.RPC.Diagnostics;

/// <summary>
/// Receives in-process structured events from an <see cref="RpcEventHub"/>. One sink instance serves every thread,
/// so implementations MUST be thread-safe (§4.5).
/// </summary>
public interface IRpcEventSink
{
    /// <summary>
    /// Says whether the sink wants events of this level and category. The hub asks for every level and category when it
    /// is built, to compute its mask, and asks again before each delivery. A sink can therefore narrow what it receives
    /// at run time, but cannot widen it beyond what it accepted at build time.
    /// </summary>
    /// <param name="level">The event level.</param>
    /// <param name="category">The event category.</param>
    /// <returns><see langword="true"/> when the sink wants the event.</returns>
    bool IsEnabled(RpcEventLevel level, RpcEventCategory category);

    /// <summary>
    /// Handles one event synchronously. Implementations MUST be fast and non-blocking and MUST NOT throw.
    /// Spans in the event are valid only during the call. The hub catches exceptions and reports them as
    /// <see cref="RpcEventId.EventSinkFaulted"/>.
    /// </summary>
    /// <param name="e">The event.</param>
    void OnEvent(in RpcEvent e);
}
