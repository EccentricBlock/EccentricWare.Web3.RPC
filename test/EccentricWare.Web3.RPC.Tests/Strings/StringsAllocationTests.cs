using EccentricWare.Web3.RPC.Buffers;
using EccentricWare.Web3.RPC.Parsing;
using static EccentricWare.Web3.RPC.Tests.Strings.StringsTestData;
using static EccentricWare.Web3.RPC.Tests.TestSupport.TestPayloads;

namespace EccentricWare.Web3.RPC.Tests.Strings;

// Zero allocations after warm-up, measured on the test's own thread.
[TestClass]
[DoNotParallelize]
public sealed class StringsAllocationTests
{
    private const int Rounds = 1_000;

    private static readonly byte[][] Keys =
    [
        Utf8("to"), Utf8("t\\u006f"), Utf8("TO"), Utf8("paramſ"), Utf8("\\uD83D\\uDE00"), Utf8(@"\uDC00abc"),
        Utf8(@"a\n\t\"""), Utf8("unknownKey"), Utf8("blocKhash"), Utf8(new string('a', 300) + @"\x"),
    ];

    [TestMethod]
    [TestCategory(Allocations.Category)]
    public void Unescaper_AllocatesNothing()
    {
        byte[] destination = new byte[512];
        Unescape(destination);

        long allocated = Allocations.OnThisThread(() =>
        {
            for (int i = 0; i < Rounds; i++)
            {
                Unescape(destination);
            }
        });

        Allocations.Check(() => Assert.AreEqual(0, allocated));
    }

    private static void Unescape(byte[] destination)
    {
        foreach (byte[] key in Keys)
        {
            _ = JsonUnescaper.Unescape(key, destination, out _);
            _ = JsonUnescaper.Unescape(key, destination.AsSpan(0, 1), out _);
        }
    }

    [TestMethod]
    [TestCategory(Allocations.Category)]
    public void GoFold_AllocatesNothing()
    {
        byte[] destination = new byte[512];
        Fold(destination);

        long allocated = Allocations.OnThisThread(() =>
        {
            for (int i = 0; i < Rounds; i++)
            {
                Fold(destination);
            }
        });

        Allocations.Check(() => Assert.AreEqual(0, allocated));
    }

    private static void Fold(byte[] destination)
    {
        foreach (byte[] key in Keys)
        {
            _ = GoFold.Equals(key, Keys[0]);
            _ = GoFold.TryFold(key, destination, out _);
        }
    }

    [TestMethod]
    [TestCategory(Allocations.Category)]
    public void KeyMatcher_AllocatesNothing()
    {
        JsonKeyMatcher matcher = new(StringsTestData.CallObject);
        byte[] scratch = new byte[JsonKeyMatcher.MaxScratchLength];
        Match(matcher, scratch);

        long allocated = Allocations.OnThisThread(() =>
        {
            for (int i = 0; i < Rounds; i++)
            {
                Match(matcher, scratch);
            }
        });

        Allocations.Check(() => Assert.AreEqual(0, allocated));
    }

    private static void Match(JsonKeyMatcher matcher, byte[] scratch)
    {
        foreach (byte[] key in Keys)
        {
            _ = matcher.Match(key, scratch, out _);
        }
    }

    [TestMethod]
    [TestCategory(Allocations.Category)]
    public void DuplicateKeySet_AllocatesNothingAfterWarmUp()
    {
        byte[][] members = new byte[200][];
        for (int i = 0; i < members.Length; i++)
        {
            members[i] = Utf8(i % 3 == 0 ? $"member{i}" : $@"Member0{i}");
        }

        DuplicateKeySet set = new(RpcBufferPool.Shared);
        UseSet(set, members);

        long allocated = Allocations.OnThisThread(() =>
        {
            for (int i = 0; i < 100; i++)
            {
                UseSet(set, members);
            }
        });

        Allocations.Check(() => Assert.AreEqual(0, allocated));
    }

    // A large hashed object, then a small linear one, with duplicates and an invalid escape in each.
    private static void UseSet(DuplicateKeySet set, byte[][] members)
    {
        set.Reset();
        foreach (byte[] member in members)
        {
            _ = set.Add(member, out _);
            _ = set.Add(member, out _);
        }

        set.Reset();
        foreach (byte[] key in Keys)
        {
            _ = set.Add(key, out _);
        }
    }
}
