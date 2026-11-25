using EccentricWare.Web3.RPC.Buffers;

namespace EccentricWare.Web3.RPC.Tests.Buffers;

/// <summary>
/// The AppContext switch is process-wide, so these tests run alone and restore it. Every other test sets poisoning
/// through the internal constructor and never reads the switch.
/// </summary>
[TestClass]
[DoNotParallelize]
public sealed class PoisonSwitchTests
{
    [TestMethod]
    public void TestRuntimeConfig_TurnsSwitchOn()
    {
        // §5.3: poisoning is on in test runs, Release included. The test csproj sets it in runtimeconfig.json. Read the
        // file itself: the other tests here restore the switch to true, so the AppContext value alone proves nothing.
        string config = Path.Combine(AppContext.BaseDirectory, typeof(PoisonSwitchTests).Assembly.GetName().Name + ".runtimeconfig.json");
        using (System.Text.Json.JsonDocument document = System.Text.Json.JsonDocument.Parse(File.ReadAllText(config)))
        {
            System.Text.Json.JsonElement value = document.RootElement.GetProperty("runtimeOptions").GetProperty("configProperties").GetProperty(RpcBufferPool.PoisonSwitchName);
            Assert.IsTrue(value.GetBoolean());
        }

        Assert.IsTrue(AppContext.TryGetSwitch(RpcBufferPool.PoisonSwitchName, out bool enabled));
        Assert.IsTrue(enabled);
        Assert.IsTrue(RpcBufferPool.ReadPoisonSwitch());
        Assert.IsTrue(new RpcBufferPool().PoisonReturnedBuffers);
        Assert.IsTrue(RpcBufferPool.Shared.PoisonReturnedBuffers);
    }

    [TestMethod]
    public void SwitchOn_PublicConstructorPoisonsReturns()
    {
        RecordingArrayPool<byte> small = new();
        RpcBufferPool pool = new(smallPool: small);
        Assert.IsTrue(pool.TryRent(64, out byte[]? array));
        array.AsSpan().Fill(0x01);

        pool.Return(array, 8);

        BufferAssert.All(small.Returns.Single().Snapshot.AsSpan(), RpcBufferPool.PoisonByte);
    }

    [TestMethod]
    public void SwitchOff_NewPoolsZeroUsedRegionOnly()
    {
        // Create Shared before flipping the switch, so the flip cannot leak into it.
        _ = RpcBufferPool.Shared;
        bool hadValue = AppContext.TryGetSwitch(RpcBufferPool.PoisonSwitchName, out bool original);
        try
        {
            AppContext.SetSwitch(RpcBufferPool.PoisonSwitchName, false);
            RecordingArrayPool<byte> small = new();
            RpcBufferPool pool = new(smallPool: small);

            Assert.IsFalse(RpcBufferPool.ReadPoisonSwitch());
            Assert.IsFalse(pool.PoisonReturnedBuffers);
            Assert.IsTrue(pool.TryRent(64, out byte[]? array));
            array.AsSpan().Fill(0x01);
            pool.Return(array, 8);

            byte[] snapshot = small.Returns.Single().Snapshot;
            BufferAssert.All(snapshot.AsSpan(0, 8), (byte)0);
            BufferAssert.All(snapshot.AsSpan(8), (byte)0x01);
        }
        finally
        {
            AppContext.SetSwitch(RpcBufferPool.PoisonSwitchName, hadValue ? original : true);
        }

        Assert.IsTrue(RpcBufferPool.Shared.PoisonReturnedBuffers, "Shared keeps the value it read at start-up.");
    }

    [TestMethod]
    public void ExistingPool_KeepsValueReadAtConstruction()
    {
        RpcBufferPool pool = new();
        bool hadValue = AppContext.TryGetSwitch(RpcBufferPool.PoisonSwitchName, out bool original);
        try
        {
            AppContext.SetSwitch(RpcBufferPool.PoisonSwitchName, false);

            Assert.IsTrue(pool.PoisonReturnedBuffers);
        }
        finally
        {
            AppContext.SetSwitch(RpcBufferPool.PoisonSwitchName, hadValue ? original : true);
        }
    }
}
