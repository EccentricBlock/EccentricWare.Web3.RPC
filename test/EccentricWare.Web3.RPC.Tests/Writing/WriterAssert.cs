using System.Buffers;
using System.Text;
using System.Text.Json;
using EccentricWare.Web3.RPC.Buffers;

namespace EccentricWare.Web3.RPC.Tests.Writing;

/// <summary>Shared checks for writer output. <see cref="JsonDocument"/> stands in for P5's response parser (plan §5 item 10).</summary>
internal static class WriterAssert
{
    internal static string Text(ReadOnlySpan<byte> utf8) => Encoding.UTF8.GetString(utf8);

    /// <summary>Asserts the bytes equal <paramref name="expected"/> and parse as one JSON value.</summary>
    internal static void Golden(string expected, ReadOnlySpan<byte> actual)
    {
        Assert.AreEqual(expected, Text(actual));
        ValidJson(actual);
    }

    internal static void ValidJson(ReadOnlySpan<byte> utf8)
    {
        using JsonDocument document = JsonDocument.Parse(utf8.ToArray());
        Assert.AreNotEqual(JsonValueKind.Undefined, document.RootElement.ValueKind);
    }

    /// <summary>A pool with a budget, poisoning on, and a private small pool so other tests cannot trim it.</summary>
    internal static RpcBufferPool BudgetPool(long maxOutstandingBytes) =>
        new(poisonReturnedBuffers: true, smallPool: ArrayPool<byte>.Create(), maxOutstandingBytes: maxOutstandingBytes);
}
