using EccentricWare.Web3.RPC.Tests.Strings;

namespace EccentricWare.Web3.RPC.Tests;

/// <summary>Work that must finish before any test runs.</summary>
[TestClass]
public sealed class TestAssemblySetup
{
    /// <summary>
    /// Runs the hash-collision searches up front and collects their garbage. They fill large-object-heap tables, and the
    /// background GCs that causes would otherwise land inside parallel tests that measure their own thread's
    /// allocations: during such a GC, <see cref="GC.GetAllocatedBytesForCurrentThread"/> reports up to one allocation
    /// quantum (8 KB) on a thread that allocated nothing.
    /// </summary>
    /// <param name="context">Unused.</param>
    [AssemblyInitialize]
    public static void Initialise(TestContext context)
    {
        _ = HashCollisions.Pairs;
        _ = HashCollisions.SameBucket;
        GC.Collect();
        GC.WaitForPendingFinalizers();
        GC.Collect();
    }
}
