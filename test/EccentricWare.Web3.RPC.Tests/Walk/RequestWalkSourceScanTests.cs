using System.Text.RegularExpressions;
using EccentricWare.Web3.RPC.Parsing;

namespace EccentricWare.Web3.RPC.Tests.Walk;

/// <summary>
/// §6.1 and R1 option B, enforced on the source: the library never uses <c>Utf8JsonReader</c>, never calls
/// <c>Skip</c> or <c>TrySkip</c>, and the iterative walk uses no <c>stackalloc</c> (§6.3). Also checks
/// <see cref="JsonUnescaper.Validate"/> against <see cref="JsonUnescaper.Unescape"/>.
/// </summary>
[TestClass]
public sealed partial class RequestWalkSourceScanTests
{
    [TestMethod]
    public void LibrarySource_HasNoUtf8JsonReaderAndNoSkip()
    {
        string src = Path.Combine(FindRepositoryRoot(), "src", "EccentricWare.Web3.RPC");
        string[] files = Directory.GetFiles(src, "*.cs", SearchOption.AllDirectories)
            .Where(static f => !f.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}", StringComparison.Ordinal))
            .ToArray();
        Assert.IsGreaterThan(50, files.Length, "The scan found the library sources.");

        var violations = new List<string>();
        foreach (string file in files)
        {
            string code = StripComments(File.ReadAllText(file));
            if (code.Contains("Utf8JsonReader", StringComparison.Ordinal))
            {
                violations.Add($"{file}: Utf8JsonReader");
            }

            if (SkipCall().IsMatch(code))
            {
                violations.Add($"{file}: Skip/TrySkip");
            }

            if (Path.GetFileName(file) is "RpcRequestWalk.cs" or "MessageWalk.cs" or "GoFold.cs" or "RequestWalkScratch.cs" && code.Contains("stackalloc", StringComparison.Ordinal))
            {
                violations.Add($"{file}: stackalloc in the walk");
            }
        }

        Assert.IsEmpty(violations, string.Join("; ", violations));
        string walk = StripComments(File.ReadAllText(files.Single(static f => Path.GetFileName(f) == "RpcRequestWalk.cs")));
        Assert.Contains("new JsonTokenizer(", walk, "The walk reads through the library's tokeniser.");
    }

    [TestMethod]
    public void StripComments_KeepsCodeAndDropsComments()
    {
        string code = StripComments("var r = new Utf8JsonReader(x); // Utf8JsonReader\n/* reader.Skip() */ reader.TrySkip();");
        Assert.Contains("Utf8JsonReader(x)", code);
        Assert.IsTrue(SkipCall().IsMatch(code));
        Assert.IsFalse(SkipCall().IsMatch("SkipWhitespace(json, pos); SkipDigits(json, i);"));
    }

    [TestMethod]
    public void Validate_AgreesWithUnescape_On100kRandomInputs()
    {
        byte[] alphabet = "\\u\"/bfnrtxDdCc089AaFf"u8.ToArray();
        var random = new Random(4242);
        byte[] destination = new byte[64];
        int invalid = 0;
        for (int n = 0; n < 100_000; n++)
        {
            byte[] source = new byte[random.Next(32)];
            for (int i = 0; i < source.Length; i++)
            {
                source[i] = alphabet[random.Next(alphabet.Length)];
            }

            JsonUnescapeStatus expected = JsonUnescaper.Unescape(source, destination, out _);
            Assert.AreNotEqual(JsonUnescapeStatus.DestinationTooSmall, expected);
            Assert.AreEqual(expected, JsonUnescaper.Validate(source), Convert.ToHexString(source));
            invalid += expected == JsonUnescapeStatus.InvalidEscape ? 1 : 0;
        }

        Assert.IsGreaterThan(10_000, invalid);
        Assert.IsLessThan(95_000, invalid);
    }

    [TestMethod]
    [DataRow("", true)]
    [DataRow("abc", true)]
    [DataRow("\\ud83d\\ude00", true)]
    [DataRow("\\uD800", false)]
    [DataRow("\\uDC00\\uD800", false)]
    [DataRow("\\uD800\\u0041", false)]
    [DataRow("\\u12", false)]
    [DataRow("a\\", false)]
    [DataRow("\\x", false)]
    public void Validate_KnownCases(string source, bool valid) =>
        Assert.AreEqual(valid ? JsonUnescapeStatus.Success : JsonUnescapeStatus.InvalidEscape, JsonUnescaper.Validate(System.Text.Encoding.UTF8.GetBytes(source)));

    [TestMethod]
    public void KeyBytesAccepted_FollowsTheDialectRules()
    {
        static bool Accepted(string key, bool geth) => GoFold.KeyBytesAccepted(System.Text.Encoding.UTF8.GetBytes(key), geth);
        string kelvin = "\u212A";
        Assert.IsTrue(Accepted("params\\u0041\\n", geth: false));
        Assert.IsFalse(Accepted("paramſ", geth: false));
        Assert.IsTrue(Accepted("paramſ", geth: true));
        Assert.IsTrue(Accepted("x" + kelvin, geth: true));
        Assert.IsFalse(Accepted("x" + kelvin, geth: false));
        Assert.IsTrue(Accepted("x\\u212a\\u017F", geth: true));
        Assert.IsFalse(Accepted("x\\u00e9", geth: true));
        Assert.IsFalse(Accepted("é", geth: true));
        Assert.IsFalse(Accepted("\\ud83d\\ude00", geth: true));
        Assert.IsFalse(GoFold.KeyBytesAccepted([0xC5], acceptGoFoldKeyBytes: true), "A truncated fold rune is not one.");
        Assert.IsFalse(GoFold.KeyBytesAccepted([0xE2, 0x84], acceptGoFoldKeyBytes: true));
        Assert.IsTrue(Accepted("\\u12", geth: false), "A malformed escape is left to I8.");
    }

    private static string StripComments(string code) => Comments().Replace(code, " ");

    private static string FindRepositoryRoot()
    {
        for (DirectoryInfo? dir = new(AppContext.BaseDirectory); dir is not null; dir = dir.Parent)
        {
            if (File.Exists(Path.Combine(dir.FullName, "EccentricWare.Web3.RPC.slnx")))
            {
                return dir.FullName;
            }
        }

        throw new InvalidOperationException("Repository root not found above " + AppContext.BaseDirectory);
    }

    [GeneratedRegex(@"\.\s*(Try)?Skip\s*\(")]
    private static partial Regex SkipCall();

    // Line and block comments. String literals rarely hold "//" in this code base; a false strip only hides code.
    [GeneratedRegex(@"//[^\n]*|/\*.*?\*/", RegexOptions.Singleline)]
    private static partial Regex Comments();
}
