namespace EccentricWare.Web3.RPC.Tests.Buffers;

internal static class BufferAssert
{
    /// <summary>Fails with the first offending index when any byte of <paramref name="bytes"/> differs from <paramref name="expected"/>.</summary>
    public static void All(ReadOnlySpan<byte> bytes, byte expected, string message = "")
    {
        int index = bytes.IndexOfAnyExcept(expected);
        if (index >= 0)
        {
            Assert.Fail($"Byte {index} of {bytes.Length} is 0x{bytes[index]:X2}, expected 0x{expected:X2}. {message}");
        }
    }
}
