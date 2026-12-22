using System.Text;

namespace EccentricWare.Web3.RPC.Benchmarks.Baselines;

/// <summary>Request payloads shared by the baseline benchmarks (spec §17.6, §18).</summary>
internal static class BaselinePayloads
{
    // ERC-20 transfer eth_call, about 400 bytes.
    public static readonly byte[] EthCall = Encoding.UTF8.GetBytes(
        """{"jsonrpc":"2.0","id":1,"method":"eth_call","params":[{"from":"0x8ba1f109551bd432803012645ac136ddd64dba72","to":"0xa0b86991c6218b36c1d19d4a2e9eb0ce3606eb48","gas":"0x1e8480","maxFeePerGas":"0x6fc23ac00","maxPriorityFeePerGas":"0x3b9aca00","value":"0x0","data":"0xa9059cbb000000000000000000000000d8da6bf26964af9d7eed9e03e53415d37aa960450000000000000000000000000000000000000000000000000de0b6b3a7640000"},"latest"]}""");

    public static readonly byte[] EthBlockNumber = Encoding.UTF8.GetBytes(
        """{"jsonrpc":"2.0","id":83,"method":"eth_blockNumber","params":[]}""");

    public static byte[] Get(BaselinePayload payload) => payload switch
    {
        BaselinePayload.EthCall => EthCall,
        BaselinePayload.EthBlockNumber => EthBlockNumber,
        _ => throw new ArgumentOutOfRangeException(nameof(payload)),
    };

    /// <summary>Malformed variants of <see cref="EthCall"/> (and a deep-nesting request).</summary>
    public static byte[] Get(MalformedCase malformed) => malformed switch
    {
        // Cut mid-way through the params array.
        MalformedCase.Truncated => EthCall.AsSpan(0, EthCall.Length - 20).ToArray(),
        // A second top-level value after a complete request.
        MalformedCase.TrailingContent => [.. EthCall, .. """{"id":2}"""u8],
        // 0xFF never appears in UTF-8. Here it replaces one hex digit inside the "data" string.
        MalformedCase.BadUtf8InString => WithByteReplaced(EthCall, "0xa9059cbb"u8, 2, 0xFF),
        // Here it replaces the opening quote of "latest", where the reader expects a value.
        MalformedCase.BadUtf8Structural => WithByteReplaced(EthCall, "\"latest\""u8, 0, 0xFF),
        // 1,000 nested arrays as params; the reader's default MaxDepth is 64.
        MalformedCase.DeepNesting =>
        [
            .. """{"jsonrpc":"2.0","id":1,"method":"eth_call","params":"""u8,
            .. Enumerable.Repeat((byte)'[', 1000),
            .. Enumerable.Repeat((byte)']', 1000),
            .. "}"u8,
        ],
        _ => throw new ArgumentOutOfRangeException(nameof(malformed)),
    };

    private static byte[] WithByteReplaced(byte[] source, ReadOnlySpan<byte> marker, int offset, byte replacement)
    {
        byte[] copy = (byte[])source.Clone();
        int index = copy.AsSpan().IndexOf(marker);
        if (index < 0)
        {
            throw new InvalidOperationException("Marker not found in payload.");
        }

        copy[index + offset] = replacement;
        return copy;
    }
}

public enum BaselinePayload
{
    EthBlockNumber,
    EthCall,
}

public enum MalformedCase
{
    Truncated,
    TrailingContent,
    BadUtf8InString,
    BadUtf8Structural,
    DeepNesting,
}
