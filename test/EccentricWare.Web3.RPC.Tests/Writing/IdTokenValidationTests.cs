using System.Buffers;
using System.Text;
using System.Text.Json;
using EccentricWare.Web3.RPC.Writing;

namespace EccentricWare.Web3.RPC.Tests.Writing;

[TestClass]
public sealed class IdTokenValidationTests
{
    [TestMethod]
    [DataRow("null")]
    [DataRow("0")]
    [DataRow("-0")]
    [DataRow("7")]
    [DataRow("-12")]
    [DataRow("1.5")]
    [DataRow("-0.25")]
    [DataRow("1e10")]
    [DataRow("1E10")]
    [DataRow("1e+2")]
    [DataRow("1.0E-3")]
    [DataRow("18446744073709551616")]
    [DataRow("\"\"")]
    [DataRow("\"a\"")]
    [DataRow("\" \"")]
    [DataRow("\"\\\"\"")]
    [DataRow("\"\\\\\"")]
    [DataRow("\"\\/\"")]
    [DataRow("\"\\b\\f\\n\\r\\t\"")]
    [DataRow("\"\\u00e9\\uABCD\"")]
    [DataRow("\"\\uD800\"")]
    [DataRow("\"é\"")]
    [DataRow("\"\U0001F600\"")]
    public void ValidToken_IsAccepted_AndEchoedExactly(string token)
    {
        byte[] bytes = Encoding.UTF8.GetBytes(token);
        Assert.IsTrue(RpcJsonOutput.IsValidIdToken(bytes));

        ArrayBufferWriter<byte> output = new();
        RpcErrorWriter writer = new(output);
        Assert.AreEqual(RpcWriteStatus.Success, writer.TryWriteError(bytes, -32600, "m"u8));

        using JsonDocument document = JsonDocument.Parse(output.WrittenMemory);
        Assert.AreEqual(token, document.RootElement.GetProperty("id").GetRawText());
    }

    [TestMethod]
    [DataRow("true")]
    [DataRow("false")]
    [DataRow("nul")]
    [DataRow("nulll")]
    [DataRow("Null")]
    [DataRow("{}")]
    [DataRow("[]")]
    [DataRow("[1]")]
    [DataRow("01")]
    [DataRow("-")]
    [DataRow("--1")]
    [DataRow("+1")]
    [DataRow("1.")]
    [DataRow(".5")]
    [DataRow("1.e5")]
    [DataRow("1e")]
    [DataRow("1e+")]
    [DataRow("1e5.0")]
    [DataRow("0x1")]
    [DataRow("1-")]
    [DataRow("NaN")]
    [DataRow("Infinity")]
    [DataRow("-Infinity")]
    [DataRow(" 1")]
    [DataRow("1 ")]
    [DataRow("\t1")]
    [DataRow("\"")]
    [DataRow("\"abc")]
    [DataRow("abc\"")]
    [DataRow("\"a\"b")]
    [DataRow("\"a\"\"")]
    [DataRow("\"\\\"")]
    [DataRow("\"\\x\"")]
    [DataRow("\"\\U0041\"")]
    [DataRow("\"\\u12\"")]
    [DataRow("\"\\u12G4\"")]
    [DataRow("'a'")]
    [DataRow("\"a\",\"b\"")]
    public void MalformedToken_IsRejected(string token) => AssertRejected(Encoding.UTF8.GetBytes(token));

    [TestMethod]
    [DataRow(new byte[] { 0x22, 0x01, 0x22 })]                  // raw control character
    [DataRow(new byte[] { 0x22, 0x09, 0x22 })]                  // raw tab
    [DataRow(new byte[] { 0x22, 0x00, 0x22 })]                  // raw NUL
    [DataRow(new byte[] { 0x22, 0xC3, 0x22 })]                  // truncated sequence
    [DataRow(new byte[] { 0x22, 0xC0, 0xAF, 0x22 })]            // overlong
    [DataRow(new byte[] { 0x22, 0xED, 0xA0, 0x80, 0x22 })]      // UTF-8-encoded surrogate
    [DataRow(new byte[] { 0x22, 0xF4, 0x90, 0x80, 0x80, 0x22 })] // above U+10FFFF
    [DataRow(new byte[] { 0x22, 0xFF, 0x22 })]
    [DataRow(new byte[] { 0x31, 0x00 })]                         // NUL after a number
    [DataRow(new byte[] { 0xEF, 0xBB, 0xBF, 0x31 })]             // BOM before a number
    public void MalformedBytes_AreRejected(byte[] token) => AssertRejected(token);

    [TestMethod]
    public void EmptyToken_MeansNull()
    {
        Assert.IsTrue(RpcJsonOutput.IsValidIdToken([]));
        ArrayBufferWriter<byte> output = new();
        RpcErrorWriter writer = new(output);
        Assert.AreEqual(RpcWriteStatus.Success, writer.TryWriteError([], -32600, "m"u8));
        WriterAssert.Golden("""{"jsonrpc":"2.0","id":null,"error":{"code":-32600,"message":"m"}}""", output.WrittenSpan);
    }

    /// <summary>
    /// Differential check: on random tokens built from JSON-significant fragments, the validator accepts exactly what
    /// <see cref="Utf8JsonReader"/> reads as one string, number or <c>null</c> with nothing around it.
    /// </summary>
    [TestMethod]
    public void RandomTokens_AgreeWithUtf8JsonReader()
    {
        string[] fragments =
        [
            "\"", "\\", "u", "0", "1", "9", "a", "F", "g", "e", "E", ".", "-", "+", "n", "null", "t", "true", "/", "b", "r",
            "D800", "00e9", " ", "\t", "é", "\U0001F600", "\u0001", "{", "[", ",", "\"\"",
        ];
        Random random = new(20261125);
        int accepted = 0;
        for (int i = 0; i < 200_000; i++)
        {
            StringBuilder builder = new();
            int count = random.Next(1, 7);
            for (int j = 0; j < count; j++)
            {
                builder.Append(fragments[random.Next(fragments.Length)]);
            }

            string text = random.Next(2) == 0 ? builder.ToString() : $"\"{builder}\"";
            byte[] token = Encoding.UTF8.GetBytes(text);
            bool expected = ReaderAccepts(token);
            Assert.AreEqual(expected, RpcJsonOutput.IsValidIdToken(token), $"Disagreement on {text}");
            accepted += expected ? 1 : 0;
        }

        // Both outcomes must be well represented for the comparison to mean anything.
        Assert.IsGreaterThan(10_000, accepted);
        Assert.IsLessThan(190_000, accepted);
    }

    private static bool ReaderAccepts(byte[] token)
    {
        if (token[0] is (byte)' ' or (byte)'\t' or (byte)'\r' or (byte)'\n' || token[^1] is (byte)' ' or (byte)'\t' or (byte)'\r' or (byte)'\n')
        {
            return false;
        }

        try
        {
            Utf8JsonReader reader = new(token);
            if (!reader.Read() || reader.TokenType is not (JsonTokenType.String or JsonTokenType.Number or JsonTokenType.Null))
            {
                return false;
            }

            return !reader.Read();
        }
        catch (JsonException)
        {
            return false;
        }
    }

    private static void AssertRejected(byte[] token)
    {
        Assert.IsFalse(RpcJsonOutput.IsValidIdToken(token));

        ArrayBufferWriter<byte> output = new();
        RpcErrorWriter writer = new(output);
        Assert.AreEqual(RpcWriteStatus.InvalidArgument, writer.TryWriteError(token, -32600, "m"u8));
        Assert.AreEqual(0, output.WrittenCount);

        ArrayBufferWriter<byte> batchOutput = new();
        RpcBatchWriter batch = new(batchOutput, isBatch: true);
        Assert.AreEqual(RpcWriteStatus.InvalidArgument, batch.TryWriteError(token, -32600, "m"u8));
        Assert.AreEqual(0, batchOutput.WrittenCount);
    }
}
