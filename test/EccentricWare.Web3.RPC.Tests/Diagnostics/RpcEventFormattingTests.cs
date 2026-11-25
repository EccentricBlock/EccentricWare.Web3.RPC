using System.Diagnostics;
using System.Text;
using EccentricWare.Web3.RPC.Diagnostics;
using EccentricWare.Web3.RPC.Methods;

namespace EccentricWare.Web3.RPC.Tests.Diagnostics;

[TestClass]
public sealed class RpcEventFormattingTests
{
    // FormatMessage

    [TestMethod]
    public void FormatMessage_MinimalEvent()
    {
        var e = new RpcEvent(RpcEventId.PayloadRejected, RpcEventLevel.Warning, RpcEventCategory.Ingest);

        Assert.AreEqual("PayloadRejected (1001) Warning Ingest", Format(e));
    }

    [TestMethod]
    public void FormatMessage_EveryField()
    {
        var trace = ActivityTraceId.CreateFromString("0123456789abcdef0123456789abcdef");
        var e = new RpcEvent(new RpcEventId(60001), RpcEventLevel.Error, RpcEventCategory.Consumer)
        {
            ExchangeId = 42,
            ConnectionId = 7,
            MessageIndex = 3,
            MethodName = "eth_call"u8,
            Status = 5,
            StatusKind = RpcStatusKind.Parse,
            ErrorCode = -32600,
            HttpStatus = 400,
            Bytes = 1234,
            Count = 9,
            RelatedId = RpcEventId.SuspiciousInput,
            Duration = TimeSpan.FromTicks(12_340),
            Flags = RpcMessageFlags.Notification | RpcMessageFlags.JsonRpcMissing,
            TraceId = trace,
            Exception = new InvalidOperationException("not in the text"),
        };

        Assert.AreEqual(
            "Event (60001) Error Consumer exchange=42 connection=7 message=3 method=eth_call status=Parse:5 code=-32600 " +
            "http=400 bytes=1234 count=9 related=SuspiciousInput(1003) duration=1.234ms flags=0x3 " +
            "trace=0123456789abcdef0123456789abcdef exception=InvalidOperationException",
            Format(e));
    }

    [TestMethod]
    public void FormatMessage_UndefinedLevelCategoryAndStatusKind_AreNumeric()
    {
        var e = new RpcEvent(new RpcEventId(60001), (RpcEventLevel)9, RpcEventCategory.Parse | RpcEventCategory.Ingest)
        {
            StatusKind = (RpcStatusKind)77,
            RelatedId = new RpcEventId(61000),
        };

        Assert.AreEqual("Event (60001) 9 3 status=77:0 related=Event(61000)", Format(e));
    }

    [TestMethod]
    public void FormatMessage_InvalidUtf8MethodName_UsesReplacementCharacter()
    {
        var e = new RpcEvent(RpcEventId.UnlistedMethod, RpcEventLevel.Information, RpcEventCategory.Classification)
        {
            MethodId = new RpcMethodId(1),
            MethodName = [(byte)'a', 0xFF, (byte)'b'],
        };

        StringAssert.EndsWith(Format(e), " method=a\uFFFDb");
    }

    [TestMethod]
    public void FormatMessage_ShortDestination_StopsAtAFieldBoundary()
    {
        var e = new RpcEvent(RpcEventId.PayloadParsed, RpcEventLevel.Debug, RpcEventCategory.Parse) { Bytes = 1234567, Count = 3 };
        string full = Format(e);

        for (int length = 0; length < full.Length; length++)
        {
            char[] buffer = new char[length];
            int written = e.FormatMessage(buffer);
            Assert.IsLessThanOrEqualTo(length, written);
            string partial = new(buffer, 0, written);
            Assert.IsTrue(full.StartsWith(partial, StringComparison.Ordinal), $"length {length}: '{partial}'");
            Assert.DoesNotEndWith("=", partial, "a field label never appears without its value");
        }

        Assert.AreEqual(0, e.FormatMessage([]));
    }

    // Method-name escaping (§13.5)

    [TestMethod]
    [DataRow("eth_call", "eth_call")]
    [DataRow("", "")]
    [DataRow("a\"b", "a\\\"b")]
    [DataRow("a\\b", "a\\\\b")]
    [DataRow("a\nb\r\t\0", "a\\u000ab\\u000d\\u0009\\u0000")]
    [DataRow("del\u007f", "del\\u007f")]
    [DataRow("c1\u0085", "c1\\u0085")]
    [DataRow("bidi\u202Eevil", "bidi\\u202eevil")]
    [DataRow("zw\u200Bsp", "zw\\u200bsp")]
    [DataRow("ls\u2028ps\u2029", "ls\\u2028ps\\u2029")]
    [DataRow("bom\uFEFF", "bom\\ufeff")]
    [DataRow("pua\uE000", "pua\\ue000")]
    [DataRow("cn\u0378", "cn\\u0378")]
    [DataRow("é日本🙂", "é日本🙂")]
    [DataRow("tag\U000E0041", "tag\\udb40\\udc41")]
    [DataRow("\u001b[31mred", "\\u001b[31mred")]
    public void EscapeMethodName_EscapesControlsQuotesAndFormatCharacters(string input, string expected)
    {
        Assert.AreEqual(expected, Escape(Encoding.UTF8.GetBytes(input)));
    }

    [TestMethod]
    public void EscapeMethodName_InvalidUtf8_BecomesHexEscapes()
    {
        Assert.AreEqual("a\\xffb", Escape([(byte)'a', 0xFF, (byte)'b']));
        Assert.AreEqual("\\xc3", Escape([0xC3]), "truncated sequence at the end");
        Assert.AreEqual("\\xed\\xa0\\x80", Escape([0xED, 0xA0, 0x80]), "encoded surrogate");
        Assert.AreEqual("\\xc0\\x80", Escape([0xC0, 0x80]), "overlong NUL");
    }

    [TestMethod]
    public void EscapeMethodName_TruncatesTo64Bytes()
    {
        Assert.AreEqual(new string('x', 64), Escape(Ascii(64)));
        Assert.AreEqual(new string('x', 64), Escape(Ascii(65)));
        Assert.AreEqual(new string('x', 64), Escape(Ascii(10_000)));
    }

    [TestMethod]
    [DataRow(62, "é", 64)]
    [DataRow(63, "é", 63)]
    [DataRow(61, "日", 64)]
    [DataRow(62, "日", 62)]
    [DataRow(63, "日", 63)]
    [DataRow(60, "🙂", 64)]
    [DataRow(61, "🙂", 61)]
    [DataRow(63, "🙂", 63)]
    public void EscapeMethodName_NeverSplitsACodePointAtTheBoundary(int asciiPrefix, string tail, int expectedBytes)
    {
        byte[] input = [.. Ascii(asciiPrefix), .. Encoding.UTF8.GetBytes(tail + tail)];

        byte[] output = EscapeBytes(input);

        Assert.HasCount(expectedBytes, output);
        Assert.IsTrue(System.Text.Unicode.Utf8.IsValid(output), "output is valid UTF-8");
        CollectionAssert.AreEqual(input[..expectedBytes], output);
    }

    [TestMethod]
    [DataRow(58, "\n", 64)]
    [DataRow(59, "\n", 59)]
    [DataRow(62, "\"", 64)]
    [DataRow(63, "\"", 63)]
    [DataRow(52, "\U000E0041", 64)]
    [DataRow(53, "\U000E0041", 53)]
    public void EscapeMethodName_NeverSplitsAnEscapeAtTheBoundary(int asciiPrefix, string tail, int expectedBytes)
    {
        byte[] output = EscapeBytes([.. Ascii(asciiPrefix), .. Encoding.UTF8.GetBytes(tail)]);

        Assert.HasCount(expectedBytes, output);
    }

    [TestMethod]
    public void EscapeMethodName_InvalidByteAtTheBoundary_IsDroppedWhole()
    {
        Assert.AreEqual(new string('x', 60) + "\\xff", Escape([.. Ascii(60), 0xFF]));
        Assert.AreEqual(new string('x', 61), Escape([.. Ascii(61), 0xFF]));
    }

    [TestMethod]
    public void EscapeMethodName_RandomInput_NeverThrowsOrOverflows()
    {
        var random = new Random(1234);
        byte[] destination = new byte[200];
        for (int i = 0; i < 20_000; i++)
        {
            byte[] input = new byte[random.Next(0, 120)];
            random.NextBytes(input);
            destination.AsSpan().Fill(0xAA);

            int written = RpcEventHub.EscapeMethodName(input, destination);

            Assert.IsInRange(0, 64, written);
            Assert.IsLessThan(0, destination.AsSpan(64).IndexOfAnyExcept((byte)0xAA), "nothing written past 64 bytes");
            Assert.IsTrue(System.Text.Unicode.Utf8.IsValid(destination.AsSpan(0, written)));
            Assert.IsFalse(destination.AsSpan(0, written).ContainsAnyInRange((byte)0, (byte)0x1F), "no raw controls");
        }
    }

    [TestMethod]
    public void EscapeMethodName_ShortDestination_IsRespected()
    {
        byte[] destination = new byte[5];

        Assert.AreEqual(5, RpcEventHub.EscapeMethodName(Ascii(10), destination));
        Assert.AreEqual(0, RpcEventHub.EscapeMethodName("\n"u8, destination));
    }

    private static string Format(in RpcEvent e)
    {
        char[] buffer = new char[512];
        return new string(buffer, 0, e.FormatMessage(buffer));
    }

    private static byte[] Ascii(int length) => Enumerable.Repeat((byte)'x', length).ToArray();

    private static byte[] EscapeBytes(byte[] input)
    {
        byte[] destination = new byte[RpcEventHub.MaxUnlistedMethodNameBytes];
        return destination[..RpcEventHub.EscapeMethodName(input, destination)];
    }

    private static string Escape(byte[] input) => Encoding.UTF8.GetString(EscapeBytes(input));
}
