using EccentricWare.Web3.RPC.Diagnostics;

namespace EccentricWare.Web3.RPC.Tests.TestSupport;

/// <summary>Counts events at or above <paramref name="minimumLevel"/>, in every category, without allocating.</summary>
/// <param name="minimumLevel">The lowest level accepted; the default, <see cref="RpcEventLevel.Trace"/>, accepts every event.</param>
internal sealed class CountingSink(RpcEventLevel minimumLevel = RpcEventLevel.Trace) : IRpcEventSink
{
    public long Count;

    public bool IsEnabled(RpcEventLevel level, RpcEventCategory category) => level >= minimumLevel;

    public void OnEvent(in RpcEvent e) => Interlocked.Increment(ref Count);
}
