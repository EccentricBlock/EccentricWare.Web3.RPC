using EccentricWare.Web3.RPC.Buffers;
using EccentricWare.Web3.RPC.Parsing;
using EccentricWare.Web3.RPC.Tests.Envelope;
using static EccentricWare.Web3.RPC.Tests.Strings.StringsTestData;

namespace EccentricWare.Web3.RPC.Tests.Strings;

// The shared deep set (§5.5): no baseline, so everything is rented and budgeted, and frames isolate nested objects.
[TestClass]
public sealed class DuplicateKeySetFrameTests
{
    private static DuplicateKeyKind Add(DuplicateKeySet set, string raw)
    {
        Assert.AreEqual(DuplicateKeySetStatus.Success, set.Add(Utf8(raw), out DuplicateKeyKind kind), raw);
        return kind;
    }

    [TestMethod]
    public void WithoutBaseline_HoldsNothing_RentsEverything_AndResetReturnsIt()
    {
        RpcBufferPool pool = EnvelopeTestKit.NewPool();
        DuplicateKeySet set = DuplicateKeySet.CreateWithoutBaseline(pool);

        DuplicateKeyFrame outer = set.PushFrame();
        Assert.AreEqual(0, pool.OutstandingBytes, "a frame rents nothing");
        Assert.AreEqual(DuplicateKeyKind.None, Add(set, "a"));
        Assert.IsGreaterThan(0L, pool.OutstandingBytes, "the first key is already rented");
        set.PopFrame(in outer);

        set.Reset();
        Assert.AreEqual(0, pool.OutstandingBytes);
        Assert.AreEqual(0, set.FrameDepth);
    }

    [TestMethod]
    public void WithoutBaseline_ARefusalIsBudgetExhausted_AndLeavesTheSetUnchanged()
    {
        RpcBufferPool pool = EnvelopeTestKit.NewPool(budget: 8);
        DuplicateKeySet set = DuplicateKeySet.CreateWithoutBaseline(pool);
        set.PushFrame();
        Assert.AreEqual(DuplicateKeySetStatus.BudgetExhausted, set.Add(Utf8("a"), out DuplicateKeyKind kind));
        Assert.AreEqual(DuplicateKeyKind.None, kind);
        Assert.AreEqual(0, set.Count);
        Assert.AreEqual(0, pool.OutstandingBytes);
    }

    [TestMethod]
    [DataRow(false, DisplayName = "plain keys")]
    [DataRow(true, DisplayName = "colliding keys")]
    public void Frames_IsolateNestedObjects_AndResumeTheParent(bool collide)
    {
        RpcBufferPool pool = EnvelopeTestKit.NewPool();
        DuplicateKeySet set = DuplicateKeySet.CreateWithoutBaseline(pool);
        string[] k = Keys(40, collide);

        // Parent: 12 keys, past LinearLimit, so it is hashed.
        DuplicateKeyFrame root = set.PushFrame();
        for (int i = 0; i < 12; i++)
        {
            Assert.AreEqual(DuplicateKeyKind.None, Add(set, k[i]));
        }

        Assert.IsTrue(set.IsHashed);

        // Child: the same names are new here, and it gets its own hashed index above the parent's.
        DuplicateKeyFrame parent = set.PushFrame();
        Assert.AreEqual(0, set.Count);
        for (int i = 0; i < 12; i++)
        {
            Assert.AreEqual(DuplicateKeyKind.None, Add(set, k[i]), "a child starts empty");
        }

        Assert.AreEqual(DuplicateKeyKind.Exact, Add(set, k[3]));
        Assert.AreEqual(DuplicateKeyKind.FoldOnly, Add(set, k[4].ToUpperInvariant()));

        // A grandchild, linear, then gone.
        DuplicateKeyFrame child = set.PushFrame();
        Assert.AreEqual(DuplicateKeyKind.None, Add(set, k[0]));
        set.PopFrame(in child);

        set.PopFrame(in parent);
        Assert.AreEqual(12, set.Count, "the parent's keys, and only those");
        Assert.IsTrue(set.IsHashed, "the parent's index is back");
        Assert.AreEqual(DuplicateKeyKind.Exact, Add(set, k[11]));
        Assert.AreEqual(DuplicateKeyKind.FoldOnly, Add(set, k[0].ToUpperInvariant()));
        for (int i = 12; i < 40; i++)
        {
            Assert.AreEqual(DuplicateKeyKind.None, Add(set, k[i]), "the parent grows and rehashes after its child");
        }

        Assert.AreEqual(DuplicateKeyKind.Exact, Add(set, k[7]));

        // A sibling child starts empty again.
        DuplicateKeyFrame sibling = set.PushFrame();
        Assert.AreEqual(DuplicateKeyKind.None, Add(set, k[7]));
        set.PopFrame(in sibling);
        set.PopFrame(in root);
        Assert.AreEqual(0, set.FrameDepth);

        set.Reset();
        Assert.AreEqual(0, pool.OutstandingBytes);
    }

    [TestMethod]
    public void PopWithoutAFrame_DoesNothing()
    {
        RpcBufferPool pool = EnvelopeTestKit.NewPool();
        DuplicateKeySet set = new(pool);
        Assert.AreEqual(DuplicateKeyKind.None, Add(set, "a"));
        set.PopFrame(new DuplicateKeyFrame(5, 5, 5, 7));
        Assert.AreEqual(1, set.Count);
        Assert.AreEqual(DuplicateKeyKind.Exact, Add(set, "a"));
    }

    [TestMethod]
    [DataRow(false, DisplayName = "plain keys")]
    [DataRow(true, DisplayName = "colliding keys")]
    public void ALinearParent_IndexesOverAPoppedChildsBuckets(bool collide)
    {
        // The child is hashed at the bucket start the parent will use; the parent's later index must ignore its stale buckets.
        RpcBufferPool pool = EnvelopeTestKit.NewPool();
        DuplicateKeySet set = DuplicateKeySet.CreateWithoutBaseline(pool);
        string[] p = Keys(20, collide);
        string[] c = Keys(30, collide, skip: 20);
        set.PushFrame();
        for (int i = 0; i < 7; i++)
        {
            Assert.AreEqual(DuplicateKeyKind.None, Add(set, p[i]));
        }

        Assert.IsFalse(set.IsHashed);
        DuplicateKeyFrame parent = set.PushFrame();
        for (int i = 0; i < 30; i++)
        {
            Assert.AreEqual(DuplicateKeyKind.None, Add(set, c[i]));
        }

        Assert.IsTrue(set.IsHashed);
        set.PopFrame(in parent);
        Assert.AreEqual(7, set.Count);
        Assert.IsFalse(set.IsHashed, "the parent was linear");

        for (int i = 7; i < 20; i++)
        {
            Assert.AreEqual(DuplicateKeyKind.None, Add(set, p[i]), "the parent becomes hashed over the child's old buckets");
        }

        Assert.IsTrue(set.IsHashed);
        Assert.AreEqual(DuplicateKeyKind.None, Add(set, c[5]), "the child's keys are gone");
        Assert.AreEqual(DuplicateKeyKind.Exact, Add(set, p[3]));
        Assert.AreEqual(DuplicateKeyKind.Exact, Add(set, p[19]));
        Assert.AreEqual(21, set.Count);
    }

    [TestMethod]
    public void RefusedGrowth_UnderAPushedFrame_LeavesBothFramesUsable()
    {
        var small = new SwitchablePool();
        RpcBufferPool pool = EnvelopeTestKit.NewPool(smallPool: small);
        DuplicateKeySet set = DuplicateKeySet.CreateWithoutBaseline(pool);
        set.PushFrame();
        for (int i = 0; i < 12; i++)
        {
            Assert.AreEqual(DuplicateKeyKind.None, Add(set, $"p{i}"));
        }

        Assert.IsTrue(set.IsHashed);
        DuplicateKeyFrame parent = set.PushFrame();
        for (int i = 0; i < 8; i++)
        {
            Assert.AreEqual(DuplicateKeyKind.None, Add(set, $"c{i}"));
        }

        // The ninth key needs the child's first index, above the parent's buckets; refuse every rent from here.
        small.Refuse = true;
        Assert.AreEqual(DuplicateKeySetStatus.BudgetExhausted, set.Add(Utf8("c8"), out DuplicateKeyKind refused));
        Assert.AreEqual(DuplicateKeyKind.None, refused);
        Assert.AreEqual(8, set.Count, "a refusal adds nothing");
        Assert.IsFalse(set.IsHashed, "the child stays linear");

        // Budget again: the child resumes where it was refused.
        small.Refuse = false;
        Assert.AreEqual(DuplicateKeyKind.Exact, Add(set, "c7"));
        Assert.AreEqual(DuplicateKeyKind.None, Add(set, "c8"));
        Assert.IsTrue(set.IsHashed);

        set.PopFrame(in parent);
        Assert.AreEqual(12, set.Count);
        Assert.IsTrue(set.IsHashed, "the parent's index survived the child's refused growth");
        Assert.AreEqual(DuplicateKeyKind.Exact, Add(set, "p11"));
        Assert.AreEqual(DuplicateKeyKind.None, Add(set, "c0"), "the child's keys are gone");

        set.Reset();
        Assert.AreEqual(0, pool.OutstandingBytes);
    }

    // Plain keys, or keys from the colliding pairs, so the frames' hash chains hold real collisions.
    private static string[] Keys(int count, bool collide, int skip = 0) => collide
        ? [.. HashCollisions.Pairs.SelectMany(p => new[] { p.A, p.B }).Skip(skip).Take(count)]
        : [.. Enumerable.Range(skip, count).Select(i => $"k{i}")];

    /// <summary>A small pool that, once <see cref="Refuse"/> is set, hands out empty arrays, which the budgeted pool refuses.</summary>
    private sealed class SwitchablePool : System.Buffers.ArrayPool<byte>
    {
        public bool Refuse { get; set; }

        public override byte[] Rent(int minimumLength) => Refuse ? [] : Shared.Rent(minimumLength);

        public override void Return(byte[] array, bool clearArray = false)
        {
            if (array.Length != 0)
            {
                Shared.Return(array, clearArray);
            }
        }
    }
}
