namespace EccentricWare.Web3.RPC.Tests;

/// <summary>Test-host settings the allocation tests depend on.</summary>
[TestClass]
public sealed class TestHostConfigurationTests
{
    /// <summary>
    /// The csproj turns the parent-process poll off through an internal MSBuild property; a rename would turn it back on
    /// silently, and its 168 B per 100 ms would make the allocation cross-check re-measure most long windows.
    /// </summary>
    [TestMethod]
    public void ParentProcessQuery_IsOff()
    {
        Assert.IsTrue(AppContext.TryGetSwitch("MSTest.EnableParentProcessQuery", out bool on), "the switch is missing from the runtime config");
        Assert.IsFalse(on, "the test host polls its parent process again");
    }
}
