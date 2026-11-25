using EccentricWare.Web3.RPC.Buffers;
using EccentricWare.Web3.RPC.Parsing;
using static EccentricWare.Web3.RPC.Tests.Strings.StringsTestData;

namespace EccentricWare.Web3.RPC.Tests.Strings;

[TestClass]
public sealed class DuplicateKeySetTests
{
    private static readonly string[] Filler = ["f0", "f1", "f2", "f3", "f4", "f5", "f6", "f7"];

    private static DuplicateKeyKind Add(DuplicateKeySet set, string raw)
    {
        Assert.AreEqual(DuplicateKeySetStatus.Success, set.Add(Utf8(raw), out DuplicateKeyKind kind), raw);
        return kind;
    }

    // Runs the same scenario in the linear path and, after LinearLimit filler keys, in the hashed path.
    private static IEnumerable<DuplicateKeySet> BothPaths(DuplicateKeyHasher? hasher = null)
    {
        DuplicateKeySet linear = hasher is null ? new(RpcBufferPool.Shared) : new(RpcBufferPool.Shared, hasher);
        yield return linear;

        DuplicateKeySet hashed = hasher is null ? new(RpcBufferPool.Shared) : new(RpcBufferPool.Shared, hasher);
        foreach (string key in Filler)
        {
            Assert.AreEqual(DuplicateKeyKind.None, Add(hashed, key));
        }

        yield return hashed;
    }

    private static void AssertSequence(DuplicateKeySet set, params (string Raw, DuplicateKeyKind Expected)[] steps)
    {
        foreach ((string raw, DuplicateKeyKind expected) in steps)
        {
            Assert.AreEqual(expected, Add(set, raw), $"{raw} (hashed: {set.IsHashed})");
        }
    }

    [TestMethod]
    public void ExactAndFoldOnlyDuplicates_AreSeparated_InBothPaths()
    {
        foreach (DuplicateKeySet set in BothPaths())
        {
            AssertSequence(set,
                ("to", DuplicateKeyKind.None),
                ("to", DuplicateKeyKind.Exact),
                ("TO", DuplicateKeyKind.FoldOnly),
                ("t\\u006f", DuplicateKeyKind.Exact),
                ("tracer", DuplicateKeyKind.None),
                ("Tracer", DuplicateKeyKind.FoldOnly),
                ("ſ", DuplicateKeyKind.None),
                ("s", DuplicateKeyKind.FoldOnly),
                ("\\u017F", DuplicateKeyKind.Exact),
                ("k", DuplicateKeyKind.None),
                ("K", DuplicateKeyKind.FoldOnly),
                ("ı", DuplicateKeyKind.None),
                ("i", DuplicateKeyKind.None),
                ("İ", DuplicateKeyKind.None),
                ("é", DuplicateKeyKind.None),
                ("É", DuplicateKeyKind.None),
                ("", DuplicateKeyKind.None),
                ("", DuplicateKeyKind.Exact));
            Assert.IsTrue(set.IsHashed, "the scenario has more than LinearLimit keys, so both sets end hashed");
        }
    }

    [TestMethod]
    public void FoldOnlyDuplicate_IsStored_SoALaterExactCopyIsExact()
    {
        foreach (DuplicateKeySet set in BothPaths())
        {
            AssertSequence(set,
                ("A", DuplicateKeyKind.None),
                ("a", DuplicateKeyKind.FoldOnly),
                ("a", DuplicateKeyKind.Exact),
                ("A", DuplicateKeyKind.Exact));
        }
    }

    [TestMethod]
    public void ExactDuplicate_IsNotStoredAgain()
    {
        foreach (DuplicateKeySet set in BothPaths())
        {
            int before = set.Count;
            AssertSequence(set, ("x", DuplicateKeyKind.None), ("x", DuplicateKeyKind.Exact), ("X", DuplicateKeyKind.FoldOnly));
            Assert.AreEqual(before + 2, set.Count);
        }
    }

    [TestMethod]
    public void LinearPath_HoldsLinearLimitKeys_ThenSwitchesToHashed()
    {
        DuplicateKeySet set = new(RpcBufferPool.Shared);
        for (int i = 0; i < DuplicateKeySet.LinearLimit; i++)
        {
            Assert.AreEqual(DuplicateKeyKind.None, Add(set, $"k{i}"));
            Assert.IsFalse(set.IsHashed);
        }

        Assert.AreEqual(DuplicateKeyKind.Exact, Add(set, "k0"));
        Assert.IsTrue(set.IsHashed, "the ninth lookup uses the index");
        Assert.AreEqual(DuplicateKeyKind.FoldOnly, Add(set, "K7"));
        Assert.AreEqual(DuplicateKeySet.LinearLimit + 1, set.Count);
    }

    [TestMethod]
    public void FoldOnlyDuplicate_AtTheNinthKey_IsFoundByTheFirstHashedLookup()
    {
        DuplicateKeySet set = new(RpcBufferPool.Shared);
        foreach (string key in Filler)
        {
            Assert.AreEqual(DuplicateKeyKind.None, Add(set, key));
        }

        Assert.IsFalse(set.IsHashed);
        Assert.AreEqual(DuplicateKeyKind.FoldOnly, Add(set, "F3"));
        Assert.IsTrue(set.IsHashed);
        Assert.AreEqual(DuplicateKeyKind.Exact, Add(set, "F3"));
    }

    // Independent oracle: the BCL unescapes, a char-level fold written from §2 folds, and a list holds the keys.
    [TestMethod]
    public void RandomOperations_MatchANaiveReferenceModel()
    {
        string longS = ((char)0x017F).ToString();
        string kelvin = ((char)0x212A).ToString();
        string[] pieces =
        [
            "a", "A", "b", "B", "s", "S", longS, "k", "K", kelvin, "ı", "i", "I", "é", "É", "x", "[", "{",
            "@@u0061", "@@u0041", "@@u017F", "@@u212A", "@@uD83D@@uDE00", "@@n", "@@uDC00", "@@q",
        ];
        for (int i = 0; i < pieces.Length; i++)
        {
            pieces[i] = pieces[i].Replace("@@", "\\", StringComparison.Ordinal);
        }

        DuplicateKeyHasher?[] hashers = [null, static _ => 0];
        foreach (DuplicateKeyHasher? hasher in hashers)
        {
            Random random = new(20261126);
            DuplicateKeySet set = hasher is null ? new(RpcBufferPool.Shared) : new(RpcBufferPool.Shared, hasher);
            List<(string Exact, string Folded)> model = [];
            for (int op = 0; op < 20_000; op++)
            {
                if (random.Next(40) == 0)
                {
                    set.Reset();
                    model.Clear();
                    continue;
                }

                string raw = string.Concat(Enumerable.Range(0, random.Next(1, 4)).Select(_ => pieces[random.Next(pieces.Length)]));
                DuplicateKeySetStatus status = set.Add(Utf8(raw), out DuplicateKeyKind kind);
                string? exact = ReferenceUnescape(raw);
                if (exact is null)
                {
                    Assert.AreEqual(DuplicateKeySetStatus.InvalidEscape, status, raw);
                    continue;
                }

                string folded = ReferenceFold(exact);
                DuplicateKeyKind expected = model.Exists(m => m.Exact == exact) ? DuplicateKeyKind.Exact
                    : model.Exists(m => m.Folded == folded) ? DuplicateKeyKind.FoldOnly
                    : DuplicateKeyKind.None;
                Assert.AreEqual(DuplicateKeySetStatus.Success, status, raw);
                Assert.AreEqual(expected, kind, raw);
                if (expected != DuplicateKeyKind.Exact)
                {
                    model.Add((exact, folded));
                }

                Assert.AreEqual(model.Count, set.Count);
            }
        }
    }

    private static string? ReferenceUnescape(string raw)
    {
        try
        {
            System.Text.Json.Utf8JsonReader reader = new(Utf8("\"" + raw + "\""));
            reader.Read();
            return reader.GetString();
        }
        catch (System.Text.Json.JsonException)
        {
            return null;
        }
        catch (InvalidOperationException)
        {
            return null;
        }
    }

    private static string ReferenceFold(string key)
    {
        char[] chars = key.ToCharArray();
        for (int i = 0; i < chars.Length; i++)
        {
            chars[i] = chars[i] switch
            {
                >= 'A' and <= 'Z' => (char)(chars[i] + 32),
                (char)0x017F => 's',
                (char)0x212A => 'k',
                _ => chars[i],
            };
        }

        return new string(chars);
    }

    [TestMethod]
    public void HashedPath_ManyKeys_AcrossIndexGrowth()
    {
        DuplicateKeySet set = new(RpcBufferPool.Shared);
        const int KeyCount = 5000;
        for (int i = 0; i < KeyCount; i++)
        {
            Assert.AreEqual(DuplicateKeyKind.None, Add(set, $"key{i}"));
        }

        for (int i = 0; i < KeyCount; i++)
        {
            Assert.AreEqual(DuplicateKeyKind.Exact, Add(set, $"key{i}"));
            Assert.AreEqual(DuplicateKeyKind.FoldOnly, Add(set, $"KEY{i}"));
            Assert.AreEqual(DuplicateKeyKind.None, Add(set, $"other{i}"));
        }

        Assert.AreEqual(3 * KeyCount, set.Count);
    }

    [TestMethod]
    public void ForcedCollisions_AreConfirmedByBytes()
    {
        DuplicateKeyHasher[] hashers = [static _ => 0, static _ => -1, static f => f.Length];
        foreach (DuplicateKeyHasher hasher in hashers)
        {
            foreach (DuplicateKeySet set in BothPaths(hasher))
            {
                for (int i = 0; i < 200; i++)
                {
                    Assert.AreEqual(DuplicateKeyKind.None, Add(set, $"c{i}"), "a shared hash is not a duplicate");
                }

                AssertSequence(set,
                    ("c7", DuplicateKeyKind.Exact),
                    ("C7", DuplicateKeyKind.FoldOnly),
                    ("ab", DuplicateKeyKind.None),
                    ("ba", DuplicateKeyKind.None),
                    ("AB", DuplicateKeyKind.FoldOnly),
                    ("ab", DuplicateKeyKind.Exact));
                Assert.IsTrue(set.IsHashed);
            }
        }
    }

    [TestMethod]
    public void Hasher_ReceivesTheFoldedForm()
    {
        List<string> seen = [];
        DuplicateKeySet set = new(RpcBufferPool.Shared, f =>
        {
            seen.Add(Hex(f));
            return 0;
        });
        foreach (string key in Filler)
        {
            Add(set, key);
        }

        seen.Clear();
        Add(set, "ſAKZ");
        Add(set, "\\u017Fa\\u212Az");

        // Switching to the index also hashes the eight filler keys, so check the last two calls.
        CollectionAssert.AreEqual(new[] { Hex("sakz"u8), Hex("sakz"u8) }, seen[^2..]);
    }

    [TestMethod]
    public void InvalidEscape_LeavesTheSetUnchanged()
    {
        foreach (DuplicateKeySet set in BothPaths())
        {
            int before = set.Count;
            foreach (string raw in (string[])[@"\uDC00abc", @"\uD800", @"\uDC00\uD800", @"a\x", @"a\"])
            {
                Assert.AreEqual(DuplicateKeySetStatus.InvalidEscape, set.Add(Utf8(raw), out DuplicateKeyKind kind), raw);
                Assert.AreEqual(DuplicateKeyKind.None, kind);
            }

            Assert.AreEqual(before, set.Count);
            AssertSequence(set, ("abc", DuplicateKeyKind.None), ("abc", DuplicateKeyKind.Exact));
        }
    }

    [TestMethod]
    public void Reset_EmptiesTheSet_AndAllowsReuseInBothModes()
    {
        DuplicateKeySet set = new(RpcBufferPool.Shared);
        for (int round = 0; round < 3; round++)
        {
            for (int i = 0; i < 100; i++)
            {
                Assert.AreEqual(DuplicateKeyKind.None, Add(set, $"r{i}"), $"round {round}");
            }

            Assert.IsTrue(set.IsHashed);
            set.Reset();
            Assert.AreEqual(0, set.Count);
            Assert.IsFalse(set.IsHashed);

            AssertSequence(set, ("r1", DuplicateKeyKind.None), ("R1", DuplicateKeyKind.FoldOnly));
            Assert.IsFalse(set.IsHashed);
            set.Reset();
        }
    }

    [TestMethod]
    public void LongKeys_GrowStorage_AndKeepEarlierKeys()
    {
        DuplicateKeySet set = new(RpcBufferPool.Shared);
        string big = new('x', 100_000);
        AssertSequence(set,
            ("a", DuplicateKeyKind.None),
            (big, DuplicateKeyKind.None),
            ("A", DuplicateKeyKind.FoldOnly),
            (big.ToUpperInvariant(), DuplicateKeyKind.FoldOnly),
            (big, DuplicateKeyKind.Exact),
            (string.Concat(Enumerable.Repeat("\\u0078", 100_000)), DuplicateKeyKind.Exact));
    }

    [TestMethod]
    public void NullHasher_IsACallerError()
    {
        Assert.ThrowsExactly<ArgumentNullException>(() => new DuplicateKeySet(null!));
        Assert.ThrowsExactly<ArgumentNullException>(() => new DuplicateKeySet(RpcBufferPool.Shared, null!));
    }
}
