using System.Text;
using EccentricWare.Web3.RPC.Benchmarks.Baselines;

namespace EccentricWare.Web3.RPC.Benchmarks.Tokeniser;

/// <summary>Valid payloads: the spec §17.6 <c>RequestParse</c> set, as in the R1 spike.</summary>
public enum TokeniserValidPayload
{
    EthBlockNumber,
    EthCall,
    RawTx1KiB,
    RawTx128KiB,
    RawTx4MiB,
    Batch10,
    Batch100,
}

/// <summary>
/// Malformed payloads: the §17.6 <c>MalformedInput</c> set (truncated, trailing, bad UTF-8, deep nesting) plus the
/// additions that make <see cref="System.Text.Json.Utf8JsonReader"/> actually throw (R1, §20 DR5), as in the R1 spike.
/// Unless noted, each case is a variant of the 412 B P0 <c>eth_call</c>.
/// </summary>
public enum TokeniserMalformedPayload
{
    TruncatedMidString,
    TruncatedMidNumber,
    TruncatedAfterColon,
    TruncatedBeforeFinalBrace,
    TrailingGarbage,
    TrailingSecondObject,
    BadUtf8Ff,
    BadUtf8Overlong,
    DepthThirtyThree,
    DepthOneThousand,
    InvalidEscape,
    RawControlCharacter,
    LeadingZero,
    TruncatedLiteral,
    TrailingComma,
    Comment,
    MissingColon,
    RawTx4MiBErrorAtEnd,
    Batch100ErrorInLastItem,
}

internal static class TokeniserPayloads
{
    private const int OneMiB = 1024 * 1024;

    private static readonly byte[] EthCall = BaselinePayloads.EthCall;

    private static readonly Dictionary<TokeniserValidPayload, byte[]> Valid = Enum.GetValues<TokeniserValidPayload>()
        .ToDictionary(static p => p, BuildValid);

    private static readonly Dictionary<TokeniserMalformedPayload, byte[]> Malformed = Enum.GetValues<TokeniserMalformedPayload>()
        .ToDictionary(static p => p, BuildMalformed);

    public static byte[] Get(TokeniserValidPayload payload) => Valid[payload];

    public static byte[] Get(TokeniserMalformedPayload payload) => Malformed[payload];

    /// <summary>Number of messages the walk reports for a valid payload.</summary>
    public static int ExpectedMessages(TokeniserValidPayload payload) => payload switch
    {
        TokeniserValidPayload.Batch10 => 10,
        TokeniserValidPayload.Batch100 => 100,
        _ => 1,
    };

    /// <summary>The status both walks must return for a malformed payload.</summary>
    public static WalkStatus ExpectedStatus(TokeniserMalformedPayload payload) => payload switch
    {
        TokeniserMalformedPayload.TrailingGarbage or TokeniserMalformedPayload.TrailingSecondObject => WalkStatus.TrailingContent,
        TokeniserMalformedPayload.BadUtf8Ff or TokeniserMalformedPayload.BadUtf8Overlong => WalkStatus.InvalidUtf8,
        TokeniserMalformedPayload.DepthThirtyThree or TokeniserMalformedPayload.DepthOneThousand => WalkStatus.DepthExceeded,
        _ => WalkStatus.InvalidJson,
    };

    private static byte[] BuildValid(TokeniserValidPayload payload) => payload switch
    {
        TokeniserValidPayload.EthBlockNumber => BaselinePayloads.EthBlockNumber,
        TokeniserValidPayload.EthCall => EthCall,
        TokeniserValidPayload.RawTx1KiB => RawTransaction(1024),
        TokeniserValidPayload.RawTx128KiB => RawTransaction(128 * 1024),
        TokeniserValidPayload.RawTx4MiB => RawTransaction(4 * OneMiB),
        TokeniserValidPayload.Batch10 => Batch(10),
        TokeniserValidPayload.Batch100 => Batch(100),
        _ => throw new ArgumentOutOfRangeException(nameof(payload)),
    };

    private static byte[] BuildMalformed(TokeniserMalformedPayload payload) => payload switch
    {
        TokeniserMalformedPayload.TruncatedMidString => CutAfter(EthCall, "\"data\":\"0xa9059cbb0000"u8),
        // Both end inside the last member, so the reader crosses the whole payload before it fails.
        TokeniserMalformedPayload.TruncatedMidNumber => IdMovedToEnd("1."u8),
        TokeniserMalformedPayload.TruncatedAfterColon => IdMovedToEnd(""u8),
        TokeniserMalformedPayload.TruncatedBeforeFinalBrace => EthCall[..^1],
        TokeniserMalformedPayload.TrailingGarbage => [.. EthCall, (byte)'x'],
        TokeniserMalformedPayload.TrailingSecondObject => [.. EthCall, .. EthCall],
        TokeniserMalformedPayload.BadUtf8Ff => Replace(EthCall, "0xa9059cbb"u8, [(byte)'0', (byte)'x', 0xFF, .. "9059cbb"u8]),
        TokeniserMalformedPayload.BadUtf8Overlong => Replace(EthCall, "0xa9059cbb"u8, [(byte)'0', (byte)'x', 0xC0, 0xAF, .. "059cbb"u8]),
        // The root object is depth 1, so 32 nested params arrays make 33.
        TokeniserMalformedPayload.DepthThirtyThree => NestedParams(32),
        TokeniserMalformedPayload.DepthOneThousand => NestedParams(1000),
        TokeniserMalformedPayload.InvalidEscape => Replace(EthCall, "0xa9059cbb"u8, "0x\\x059cbb"u8),
        TokeniserMalformedPayload.RawControlCharacter => Replace(EthCall, "0xa9059cbb"u8, [(byte)'0', (byte)'x', 0x01, .. "9059cbb"u8]),
        TokeniserMalformedPayload.LeadingZero => Replace(EthCall, "\"id\":1,"u8, "\"id\":01,"u8),
        TokeniserMalformedPayload.TruncatedLiteral => Replace(EthCall, "\"latest\"]"u8, "tru]"u8),
        TokeniserMalformedPayload.TrailingComma => Replace(EthCall, "\"latest\"]"u8, "\"latest\",]"u8),
        TokeniserMalformedPayload.Comment => Replace(EthCall, "\"params\":"u8, "/*c*/\"params\":"u8),
        TokeniserMalformedPayload.MissingColon => Replace(EthCall, "\"method\":"u8, "\"method\" "u8),
        // The reader must cross the whole 4 MiB hex string before it finds the missing final brace.
        TokeniserMalformedPayload.RawTx4MiBErrorAtEnd => RawTransaction(4 * OneMiB)[..^1],
        TokeniserMalformedPayload.Batch100ErrorInLastItem => BatchWithBrokenLastItem(100),
        _ => throw new ArgumentOutOfRangeException(nameof(payload)),
    };

    // {"jsonrpc":"2.0","id":1,"method":"eth_sendRawTransaction","params":["0x…"]} of exactly totalBytes bytes.
    private static byte[] RawTransaction(int totalBytes)
    {
        ReadOnlySpan<byte> prefix = "{\"jsonrpc\":\"2.0\",\"id\":1,\"method\":\"eth_sendRawTransaction\",\"params\":[\"0x"u8;
        ReadOnlySpan<byte> suffix = "\"]}"u8;
        int hexDigits = (totalBytes - prefix.Length - suffix.Length) & ~1;
        var bytes = new byte[prefix.Length + hexDigits + suffix.Length];
        prefix.CopyTo(bytes);
        var random = new Random(20261125);
        ReadOnlySpan<byte> hex = "0123456789abcdef"u8;
        for (int i = 0; i < hexDigits; i++)
        {
            bytes[prefix.Length + i] = hex[random.Next(16)];
        }

        suffix.CopyTo(bytes.AsSpan(prefix.Length + hexDigits));
        return bytes;
    }

    private static string BatchItem(int id) =>
        $$"""{"jsonrpc":"2.0","id":{{id}},"method":"eth_getBalance","params":["0x8ba1f109551bd432803012645ac136ddd64dba72","latest"]}""";

    private static byte[] Batch(int items) =>
        Encoding.UTF8.GetBytes("[" + string.Join(",", Enumerable.Range(1, items).Select(BatchItem)) + "]");

    private static byte[] BatchWithBrokenLastItem(int items)
    {
        string last = BatchItem(items).Replace("\"method\":", "\"method\" ", StringComparison.Ordinal);
        return Encoding.UTF8.GetBytes(
            "[" + string.Join(",", Enumerable.Range(1, items - 1).Select(BatchItem)) + "," + last + "]");
    }

    private static byte[] NestedParams(int arrays) =>
    [
        .. """{"jsonrpc":"2.0","id":1,"method":"eth_call","params":"""u8,
        .. Enumerable.Repeat((byte)'[', arrays),
        .. Enumerable.Repeat((byte)']', arrays),
        .. "}"u8,
    ];

    // The eth_call with its id moved to the end and cut after "id": plus the given bytes: {…,"latest"],"id":1.
    private static byte[] IdMovedToEnd(ReadOnlySpan<byte> idPrefix)
    {
        byte[] withoutId = Replace(EthCall, "\"id\":1,"u8, ""u8);
        return Replace(withoutId, "\"latest\"]}"u8, [.. "\"latest\"],\"id\":"u8, .. idPrefix]);
    }

    private static byte[] CutAfter(byte[] source, ReadOnlySpan<byte> marker) => source[..(Find(source, marker) + marker.Length)];

    private static byte[] Replace(byte[] source, ReadOnlySpan<byte> marker, ReadOnlySpan<byte> replacement)
    {
        int index = Find(source, marker);
        return [.. source.AsSpan(0, index), .. replacement, .. source.AsSpan(index + marker.Length)];
    }

    private static int Find(byte[] source, ReadOnlySpan<byte> marker)
    {
        int index = source.AsSpan().IndexOf(marker);
        return index >= 0 ? index : throw new InvalidOperationException("Marker not found in payload.");
    }
}
