using System.Text;

namespace EccentricWare.Web3.RPC.Tests.Tokeniser;

/// <summary>The grammar pieces the tokeniser, the batch id check, the unescaper and the writers share.</summary>
[TestClass]
public sealed class JsonGrammarTests
{
    [TestMethod]
    public void HexValue_MatchesTheBclForEveryByte()
    {
        for (int b = 0; b < 256; b++)
        {
            int expected = char.IsAsciiHexDigit((char)b) ? Convert.ToInt32(((char)b).ToString(), 16) : -1;
            Assert.AreEqual(expected, JsonGrammar.HexValue((byte)b), $"0x{b:X2}");
        }

        Assert.IsTrue(JsonGrammar.HexDigits.SequenceEqual("0123456789abcdef"u8));
    }

    [TestMethod]
    [DataRow("0", "0", "", "", false, false)]
    [DataRow("-12.50e+3", "12", "50", "3", true, false)]
    [DataRow("7E-08", "7", "", "08", false, true)]
    [DataRow("1x", "1", "", "", false, false)]
    public void ScanNumber_ReturnsTheEndAndTheParts(string text, string integerDigits, string fraction, string exponent, bool negative, bool exponentNegative)
    {
        byte[] json = Encoding.ASCII.GetBytes(text);

        int end = JsonGrammar.ScanNumber(json, 0, out JsonNumber number);

        Assert.AreEqual(text.TrimEnd('x').Length, end, "what follows the number is the caller's");
        Assert.AreEqual(integerDigits, Encoding.ASCII.GetString(number.Integer));
        Assert.AreEqual(fraction, Encoding.ASCII.GetString(number.Fraction));
        Assert.AreEqual(exponent, Encoding.ASCII.GetString(number.Exponent));
        Assert.AreEqual(negative, number.Negative);
        Assert.AreEqual(exponentNegative, number.ExponentNegative);
    }

    [TestMethod]
    [DataRow("", 0)]
    [DataRow("-", 1)]
    [DataRow("-x", 1)]
    [DataRow(".5", 0)]
    [DataRow("1.", 2)]
    [DataRow("1.e", 2)]
    [DataRow("1e", 2)]
    [DataRow("1e+", 3)]
    [DataRow("1E-x", 3)]
    public void ScanNumber_ReportsWhereTheGrammarBreaks(string text, int offset)
    {
        int end = JsonGrammar.ScanNumber(Encoding.ASCII.GetBytes(text), 0, out JsonNumber number);

        Assert.AreEqual(~offset, end);
        Assert.IsTrue(number.Integer.IsEmpty, "no parts on failure");
    }

    [TestMethod]
    public void ScanNumber_StartsAtTheGivenOffset()
    {
        Assert.AreEqual(5, JsonGrammar.ScanNumber("[1,23]"u8, 3, out JsonNumber number));
        Assert.IsTrue(number.Integer.SequenceEqual("23"u8));
    }
}
