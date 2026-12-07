using System.Text;
using EccentricWare.Web3.RPC.Parsing;
using static EccentricWare.Web3.RPC.Tests.Strings.StringsTestData;
using static EccentricWare.Web3.RPC.Tests.TestSupport.TestPayloads;

namespace EccentricWare.Web3.RPC.Tests.Strings;

[TestClass]
public sealed class GoFoldTests
{
    private static readonly int[] ExpectedFoldRunes = [0x017F, 0x212A];

    private static bool FoldEquals(string left, string right) => GoFold.Equals(Utf8(left), Utf8(right));

    [TestMethod]
    [DataRow("to", "to")]
    [DataRow("to", "TO")]
    [DataRow("To", "tO")]
    [DataRow("jsonrpc", "JSONRPC")]
    [DataRow("", "")]
    [DataRow("ſ", "s")]
    [DataRow("ſ", "S")]
    [DataRow("ſ", "ſ")]
    [DataRow("K", "k")]
    [DataRow("K", "K")]
    [DataRow("paramſ", "params")]
    [DataRow("PARAMſ", "params")]
    [DataRow("blocKhash", "blockHash")]
    [DataRow("ſtorageKeyſ", "storageKeys")]
    [DataRow("é", "é")]
    public void FoldEqualPairs_AreEqual(string left, string right)
    {
        Assert.IsTrue(FoldEquals(left, right));
        Assert.IsTrue(FoldEquals(right, left));
    }

    [TestMethod]
    [DataRow("ı", "i", DisplayName = "U+0131 dotless i")]
    [DataRow("ı", "I", DisplayName = "U+0131 dotless i, upper")]
    [DataRow("İ", "i", DisplayName = "U+0130 dotted I")]
    [DataRow("İ", "I", DisplayName = "U+0130 dotted I, upper")]
    [DataRow("ıd", "id", DisplayName = "dotless i in a key")]
    [DataRow("é", "É", DisplayName = "non-ASCII case pair")]
    [DataRow("é", "e", DisplayName = "accented letter")]
    [DataRow("Ｓ", "s", DisplayName = "U+FF33 fullwidth S")]
    [DataRow("К", "k", DisplayName = "U+041A Cyrillic Ka")]
    [DataRow("ẛ", "s", DisplayName = "U+1E9B long s with dot")]
    [DataRow("ß", "ss", DisplayName = "sharp s")]
    [DataRow("s", "ss", DisplayName = "length")]
    [DataRow("", "a", DisplayName = "empty against one byte")]
    [DataRow("to", "too", DisplayName = "prefix")]
    [DataRow("ſ", "ſſ", DisplayName = "fold rune prefix")]
    public void NonFoldPairs_AreNotEqual(string left, string right)
    {
        Assert.IsFalse(FoldEquals(left, right));
        Assert.IsFalse(FoldEquals(right, left));
    }

    // Bytes that differ only in bit 0x20 but are not letters: @ `, [ {, \ |, ] }, ^ ~, _ DEL, and digits against control bytes.
    [TestMethod]
    public void EveryAsciiPair_FoldsOnlyForLetters()
    {
        for (int a = 0; a < 0x80; a++)
        {
            for (int b = 0; b < 0x80; b++)
            {
                bool expected = a == b || (char.IsAsciiLetter((char)a) && char.ToLowerInvariant((char)a) == char.ToLowerInvariant((char)b));
                Assert.AreEqual(expected, GoFold.Equals([(byte)a], [(byte)b]), $"0x{a:X2} 0x{b:X2}");
            }
        }
    }

    // F9: an exhaustive scan of U+0080 to U+10FFFF found exactly two runes that fold to ASCII.
    [TestMethod]
    public void EveryNonAsciiScalar_FoldsToAsciiOnlyForLongSAndKelvin()
    {
        byte[] encoded = new byte[4];
        byte[] folded = new byte[4];
        List<int> foldsToAscii = [];
        for (int cp = 0x80; cp <= 0x10FFFF; cp++)
        {
            if (!Rune.IsValid(cp))
            {
                continue;
            }

            int length = new Rune(cp).EncodeToUtf8(encoded);
            Assert.IsTrue(GoFold.TryFold(encoded.AsSpan(0, length), folded, out int written));
            if (written == 1 && folded[0] < 0x80)
            {
                foldsToAscii.Add(cp);
            }
            else
            {
                CollectionAssert.AreEqual(encoded.AsSpan(0, length).ToArray(), folded.AsSpan(0, written).ToArray(), $"U+{cp:X4} changed");
            }
        }

        CollectionAssert.AreEqual(ExpectedFoldRunes, foldsToAscii);
    }

    [TestMethod]
    [DataRow("", "")]
    [DataRow("AbC", "616263")]
    [DataRow("ſK", "736B")]
    [DataRow("[@é]", "5B40C3A95D")]
    public void TryFold_WritesFoldedForm(string source, string expectedHex)
    {
        byte[] input = Utf8(source);
        byte[] destination = new byte[input.Length];

        Assert.IsTrue(GoFold.TryFold(input, destination, out int written));
        Assert.AreEqual(expectedHex, Hex(destination.AsSpan(0, written)));
    }

    [TestMethod]
    public void TryFold_ShortDestination_ReturnsFalse()
    {
        Assert.IsFalse(GoFold.TryFold("abc"u8, new byte[2], out int written));
        Assert.AreEqual(0, written);
        Assert.IsTrue(GoFold.TryFold("ſ"u8, new byte[1], out written), "ſ folds to one byte");
        Assert.AreEqual(1, written);
    }

    [TestMethod]
    [DataRow(new byte[] { 0xC5 }, new byte[] { (byte)'s' })]
    [DataRow(new byte[] { 0xC5, (byte)'s' }, new byte[] { (byte)'s', (byte)'s' })]
    [DataRow(new byte[] { 0xE2, 0x84 }, new byte[] { (byte)'k' })]
    [DataRow(new byte[] { 0xE2, 0x84, 0xAB }, new byte[] { (byte)'k' })]
    [DataRow(new byte[] { 0xBF }, new byte[] { (byte)'s' })]
    [DataRow(new byte[] { 0xFF }, new byte[] { 0xFF - 0x20 })]
    public void InvalidUtf8_DoesNotFold(byte[] left, byte[] right)
    {
        Assert.IsFalse(GoFold.Equals(left, right));
        Assert.IsTrue(GoFold.Equals(left, left));
    }

    [TestMethod]
    public void ByteArrayArguments_BindToTheSpanOverload()
    {
        byte[] lower = Utf8("to");
        byte[] upper = Utf8("TO");

        Assert.IsTrue(GoFold.Equals(lower, upper), "byte[] arguments must not bind to object.Equals");
    }
}
