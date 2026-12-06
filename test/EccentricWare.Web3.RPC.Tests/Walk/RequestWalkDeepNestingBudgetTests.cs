using System.Text;
using EccentricWare.Web3.RPC.Buffers;
using EccentricWare.Web3.RPC.Parsing;
using EccentricWare.Web3.RPC.Tests.Envelope;

namespace EccentricWare.Web3.RPC.Tests.Walk;

/// <summary>
/// §5.5 and §15.2: duplicate detection keeps unbudgeted storage for the first <see cref="RequestWalkScratch.BaselineDepths"/>
/// object depths only. Deeper objects share one set without a baseline, as a stack of frames, so a deeply nested
/// request is charged to the budget instead of leaving megabytes on the pooled state. Review finding: at MaxDepth
/// 4,096, a 24 KB payload nested 4,000 deep left 12.6 MB unbudgeted.
/// </summary>
[TestClass]
[DoNotParallelize]
public sealed class RequestWalkDeepNestingBudgetTests
{
    private const int Deep = 4_000;

    // The bound the finding asks for, as a literal: 8 baselines of 2,944 bytes.
    private const long FixedBaselineBytes = 8 * 2_944;

    // Object params (§6.5 object-params row) allowed, so the nesting under params is all these tests exercise.
    private static readonly RpcParserOptions DeepStrict = WalkKit.With(WalkKit.StrictObjectParams, l => l with { MaxDepth = 4_096, MaxDepthCeiling = 4_096 });

    private static readonly RpcParserOptions DeepCompatible = WalkKit.With(WalkKit.Compatible, l => l with { MaxDepth = 4_096, MaxDepthCeiling = 4_096 });

    /// <summary>A request whose params nest <paramref name="depth"/> objects, each with one key "a"; the innermost holds <paramref name="inner"/>.</summary>
    private static string DeepParams(int depth, string inner = "1") =>
        """{"jsonrpc":"2.0","id":1,"method":"m","params":""" + string.Concat(Enumerable.Repeat("""{"a":""", depth)) + inner + new string('}', depth) + "}";

    /// <summary>A request whose params wrap <paramref name="objectJson"/> so that its <c>{</c> sits at object depth <paramref name="depth"/> (at least 2).</summary>
    private static string At(int depth, string objectJson) => DeepParams(depth - 1, objectJson);

    [TestMethod]
    public void NestingAt4096_LeavesAtMostTheFixedBaselineUnbudgeted()
    {
        byte[] payload = WalkKit.Utf8(DeepParams(Deep));
        Assert.IsLessThan(32 * 1024, payload.Length, "a payload of about 28 KB");

        using WalkResult r = WalkKit.Walk(payload, DeepStrict);

        Assert.AreEqual(RpcParseStatus.Success, r.Error.Status);
        Assert.AreEqual(RpcMessageStatus.Success, r.Status, "single keys at every depth: no duplicate");

        // Replay the walk's object nesting on its own scratch: every depth past the baselines gets the one shared set,
        // which has no baseline (DuplicateKeySetFrameTests), so the unbudgeted storage is the 8 baselines.
        RequestWalkScratch scratch = r.State.WalkScratch!;
        HashSet<DuplicateKeySet> sets = new(ReferenceEqualityComparer.Instance);
        for (int depth = 0; depth < Deep; depth++)
        {
            scratch.BeginObject(depth);
            sets.Add(scratch.SetAt(depth));
        }

        for (int depth = Deep - 1; depth >= 0; depth--)
        {
            scratch.EndObject(depth);
        }

        scratch.Release();
        Assert.HasCount(RequestWalkScratch.BaselineDepths + 1, sets, "8 baseline sets and one shared deep set");
    }

    [TestMethod]
    public void NestingAt4096_AllocatesNoMoreThanNestingJustPastTheBaselines()
    {
        // Measured, not modelled: both walks prepare the same MaxDepth bookkeeping and fill the 8 baseline sets, so the
        // only way the deep walk could allocate more is unbudgeted storage per deep object (11.8 MB at 4,000 baselines).
        // Its deep keys are rented from the pool instead, and all of them come back.
        byte[] shallow = WalkKit.Utf8(DeepParams(RequestWalkScratch.BaselineDepths + 2));
        byte[] deep = WalkKit.Utf8(DeepParams(Deep));
        ColdWalkAllocation(shallow);
        ColdWalkAllocation(deep);

        long shallowBytes = ColdWalkAllocation(shallow);
        long deepBytes = ColdWalkAllocation(deep);

        Assert.IsLessThan(1024L, Math.Abs(deepBytes - shallowBytes), $"deep {deepBytes} B, just past the baselines {shallowBytes} B");
        Assert.IsGreaterThan(FixedBaselineBytes, deepBytes, "the 8 baselines are allocated on a cold state");
        Assert.IsLessThan(FixedBaselineBytes + (4_096L * 48) + (32 * 1024), deepBytes, "baselines plus per-depth bookkeeping only");
    }

    // The bytes a walk allocates on a fresh pool and state, with a borrowed payload so nothing is rented for it.
    private static long ColdWalkAllocation(byte[] payload)
    {
        RpcBufferPool pool = EnvelopeTestKit.NewPool(capacity: 1);
        long before = GC.GetAllocatedBytesForCurrentThread();
        EnvelopeState state = WalkKit.Attach(pool, payload, DeepStrict, borrowed: true);
        RpcRequestWalk.Walk(state, DeepStrict, WalkKit.Registry);
        long allocated = GC.GetAllocatedBytesForCurrentThread() - before;
        Assert.AreEqual(RpcMessageStatus.Success, state.GetMessageRef(0).Status);
        Interlocked.Increment(ref state.Generation);
        state.ReleaseAndReturn();
        Assert.AreEqual(0, pool.OutstandingBytes, "every deep key went back to the pool");
        return allocated;
    }

    [TestMethod]
    public void NestingAt4096_ChargesTheBudget_AndARefusalIsArenaExhausted()
    {
        byte[] payload = WalkKit.Utf8(DeepParams(Deep));

        // Unlimited: the deep keys are rented from the pool, and all of it comes back.
        var recording = new RecordingPeakPool();
        RpcBufferPool open = EnvelopeTestKit.NewPool(smallPool: recording);
        using (WalkResult r = WalkKit.Walk(payload, DeepStrict, open))
        {
            Assert.AreEqual(RpcMessageStatus.Success, r.Status);
            long afterWalk = open.OutstandingBytes;
            Assert.IsGreaterThan(afterWalk + (64 * 1024), recording.PeakOutstanding, "the ~4,000 deep frames' keys and entries went through the budgeted pool");
        }

        Assert.AreEqual(0, open.OutstandingBytes);

        // A budget that covers the payload but not the deep keys: the walk is refused, not unbounded.
        RpcBufferPool tight = EnvelopeTestKit.NewPool(budget: 64 * 1024);
        using (WalkResult r = WalkKit.Walk(payload, DeepStrict, tight))
        {
            Assert.AreEqual(RpcParseStatus.Success, r.Error.Status);
            Assert.AreEqual(RpcMessageStatus.ArenaExhausted, r.Status);
            Assert.IsTrue(r.State.BudgetRefused);
        }

        Assert.AreEqual(0, tight.OutstandingBytes);
    }

    [TestMethod]
    public void NestingAt4096_AllocatesNothingAfterWarmUp()
    {
        RpcBufferPool pool = EnvelopeTestKit.NewPool(capacity: 1);
        byte[] payload = WalkKit.Utf8(DeepParams(Deep));
        for (int i = 0; i < 3; i++)
        {
            using WalkResult warm = WalkKit.Walk(payload, DeepStrict, pool, borrowed: true);
            Assert.AreEqual(RpcMessageStatus.Success, warm.Status);
        }

        long before = GC.GetAllocatedBytesForCurrentThread();
        for (int i = 0; i < 4; i++)
        {
            EnvelopeState state = WalkKit.Attach(pool, payload, DeepStrict, borrowed: true);
            RpcRequestWalk.Walk(state, DeepStrict, WalkKit.Registry);
            Interlocked.Increment(ref state.Generation);
            state.ReleaseAndReturn();
        }

        Assert.AreEqual(0, GC.GetAllocatedBytesForCurrentThread() - before);
        Assert.AreEqual(0, pool.OutstandingBytes);
    }

    // The shared deep set must classify exactly as a set of its own does: compare each object at depth 2 (own set)
    // with the same object at depths around and well past the boundary.
    [TestMethod]
    [DataRow("""{"a":1,"a":2}""", DisplayName = "exact duplicate")]
    [DataRow("""{"a":1,"A":2}""", DisplayName = "fold-only duplicate")]
    [DataRow("""{"a":{"x":1},"a":2}""", DisplayName = "parent key repeated after a child closes")]
    [DataRow("""{"a":{"a":{"a":1}}}""", DisplayName = "child keys never collide with the parent's")]
    [DataRow("""{"x":{"a":1,"b":2},"y":{"a":1,"b":2}}""", DisplayName = "siblings start empty")]
    [DataRow("""{"x":{"a":1},"y":{"a":1,"a":2}}""", DisplayName = "duplicate in the second sibling")]
    [DataRow("""{"a":1,"b":{"c":1},"c":2,"b":3}""", DisplayName = "child's key reused by the parent, then a real duplicate")]
    [DataRow("{\"a\":\"\\u0061\",\"\\u0061\":1}", DisplayName = "escaped duplicate")]
    [DataRow("{\"a\":1,\"\\uD800\":2}", DisplayName = "invalid escape")]
    public void DeepObjects_ClassifyLikeShallowOnes(string objectJson)
    {
        foreach (RpcParserOptions options in new[] { DeepStrict, DeepCompatible })
        {
            using WalkResult shallow = WalkKit.Walk(At(2, objectJson), options);
            foreach (int depth in new[] { 7, 8, 9, 20, 300 })
            {
                using WalkResult deep = WalkKit.Walk(At(depth, objectJson), options);
                string context = $"{objectJson} at depth {depth}";
                Assert.AreEqual(shallow.Status, deep.Status, context);
                Assert.AreEqual(shallow.Flags, deep.Flags, context);
                int shift = depth - 2;
                int expectedOffset = shallow.ErrorOffset < 0 ? -1 : shallow.ErrorOffset + (shift * """{"a":""".Length);
                Assert.AreEqual(expectedOffset, deep.ErrorOffset, context);
            }
        }
    }

    [TestMethod]
    public void DeepHashedFrames_SurviveAChildInBetween()
    {
        // More than LinearLimit keys, so the parent frame is hashed; the child is hashed too, above it.
        string keys = string.Join(",", Enumerable.Range(0, 20).Select(i => $"\"k{i}\":{i}"));
        string clean = "{" + keys + ",\"child\":{" + keys + "},\"tail\":1}";
        string duplicate = "{" + keys + ",\"child\":{" + keys + "},\"k5\":1}";
        string childDuplicate = "{" + keys + ",\"child\":{" + keys + ",\"k19\":0},\"tail\":1}";
        foreach (int depth in new[] { 2, 12 })
        {
            using WalkResult ok = WalkKit.Walk(At(depth, clean), DeepStrict);
            Assert.AreEqual(RpcMessageStatus.Success, ok.Status, $"depth {depth}");

            using WalkResult bad = WalkKit.Walk(At(depth, duplicate), DeepStrict);
            Assert.AreEqual(RpcMessageStatus.DuplicateKey, bad.Status, $"depth {depth}");
            Assert.AreEqual(bad.OffsetOf("\"k5\":1}"), bad.ErrorOffset, $"depth {depth}");

            using WalkResult inChild = WalkKit.Walk(At(depth, childDuplicate), DeepStrict);
            Assert.AreEqual(RpcMessageStatus.DuplicateKey, inChild.Status, $"depth {depth}");
            Assert.AreEqual(inChild.OffsetOf("\"k19\":0"), inChild.ErrorOffset, $"depth {depth}");
        }
    }

    [TestMethod]
    public void AfterAFailedDeepWalk_TheNextWalkStartsClean()
    {
        // A syntax error leaves deep frames open; Release must reset the shared set so the next payload is unaffected.
        RpcBufferPool pool = EnvelopeTestKit.NewPool(capacity: 1);
        byte[] broken = WalkKit.Utf8(At(30, """{"a":1,"b":"""));
        using (WalkResult failed = WalkKit.Walk(broken, DeepStrict, pool, borrowed: true))
        {
            Assert.AreEqual(RpcParseStatus.InvalidJson, failed.Error.Status);
            Assert.AreEqual(0, pool.OutstandingBytes, "borrowed payload, no arena use: the walk returned every rented key buffer");
        }

        // Same pooled state (capacity 1): "a" at depth 30 must not see the failed walk's "a".
        using WalkResult next = WalkKit.Walk(At(30, """{"a":1,"b":2}"""), DeepStrict, pool);
        Assert.AreEqual(RpcMessageStatus.Success, next.Status);
    }

    /// <summary>
    /// Params of <paramref name="levels"/> objects <c>{"k":[ ... ],"t":0}</c>, each holding the next inside an array, so
    /// objects and arrays alternate far past the baseline depths; <paramref name="inner"/> sits in the innermost array and
    /// <paramref name="innermostTail"/> follows that array in the deepest object.
    /// </summary>
    private static string Interleaved(int levels, string inner, string innermostTail = ",\"t\":0") =>
        """{"jsonrpc":"2.0","id":1,"method":"m","params":""" + string.Concat(Enumerable.Repeat("""{"k":[""", levels)) + inner
        + "]" + innermostTail + "}" + string.Concat(Enumerable.Repeat("""],"t":0}""", levels - 1)) + "}";

    [TestMethod]
    public void ArraysBetweenDeepObjects_KeepEachObjectsKeysApart()
    {
        // Objects at depths 1, 3, ..., 39 and arrays between them: the shared deep set holds one frame per open object,
        // fewer than the deep depths. Runs the walk's frame checks in Debug builds too.
        const int Levels = 20;
        using (WalkResult distinct = WalkKit.Walk(Interleaved(Levels, """{"k":1,"t":2}"""), DeepStrict))
        {
            distinct.AssertSuccess();
        }

        using (WalkResult innermost = WalkKit.Walk(Interleaved(Levels, """{"a":1,"a":2}"""), DeepStrict))
        {
            innermost.AssertMessage(RpcMessageStatus.DuplicateKey, "\"a\"", 1);
        }

        // The deepest object's frame resumes after its child array closes, so its own repeated "k" is found.
        using (WalkResult resumed = WalkKit.Walk(Interleaved(Levels, """{"t":1}""", innermostTail: ""","k":0"""), DeepStrict))
        {
            resumed.AssertMessage(RpcMessageStatus.DuplicateKey, "\"k\"", Levels);
        }
    }

    [TestMethod]
    public void AnArrayDepthBetweenDeepObjects_HoldsNoFrame()
    {
        RpcBufferPool pool = EnvelopeTestKit.NewPool();
        var scratch = new RequestWalkScratch(pool);
        scratch.Prepare(32);
        for (int depth = 0; depth <= 8; depth++)
        {
            scratch.BeginObject(depth);
        }

        // Depth 9 is an array, so the object at depth 10 is only the second deep frame.
        scratch.BeginObject(10);
        Assert.AreEqual(DuplicateKeySetStatus.Success, scratch.SetAt(10).Add(WalkKit.Utf8("a"), out DuplicateKeyKind child));
        Assert.AreEqual(DuplicateKeyKind.None, child);
        scratch.EndObject(10);

        Assert.AreEqual(DuplicateKeySetStatus.Success, scratch.SetAt(8).Add(WalkKit.Utf8("a"), out DuplicateKeyKind parent));
        Assert.AreEqual(DuplicateKeyKind.None, parent, "depth 8 never saw depth 10's keys");
        Assert.AreEqual(DuplicateKeySetStatus.Success, scratch.SetAt(8).Add(WalkKit.Utf8("a"), out DuplicateKeyKind again));
        Assert.AreEqual(DuplicateKeyKind.Exact, again);
        scratch.Release();
        Assert.AreEqual(0, pool.OutstandingBytes);
    }

    [TestMethod]
    public void ClosingTheOutermostDeepObject_ReturnsTheDeepStorage()
    {
        // A closed deep object must not keep budget from the rest of the walk (a later escaped method or batch item).
        RpcBufferPool pool = EnvelopeTestKit.NewPool();
        var scratch = new RequestWalkScratch(pool);
        scratch.Prepare(32);
        for (int depth = 0; depth <= 9; depth++)
        {
            scratch.BeginObject(depth);
        }

        for (int i = 0; i < 100; i++)
        {
            Assert.AreEqual(DuplicateKeySetStatus.Success, scratch.SetAt(9).Add(WalkKit.Utf8($"key{i:D4}"), out DuplicateKeyKind kind));
            Assert.AreEqual(DuplicateKeyKind.None, kind);
        }

        long held = pool.OutstandingBytes;
        Assert.IsGreaterThan(0L, held, "the deep keys are rented");

        scratch.EndObject(9);
        Assert.AreEqual(held, pool.OutstandingBytes, "depth 8 is still open, so the shared storage stays");
        Assert.AreEqual(DuplicateKeySetStatus.Success, scratch.SetAt(8).Add(WalkKit.Utf8("key0001"), out DuplicateKeyKind parentKind));
        Assert.AreEqual(DuplicateKeyKind.None, parentKind, "depth 8 never saw depth 9's keys");

        scratch.EndObject(8);
        Assert.AreEqual(0, pool.OutstandingBytes, "the outermost deep object closed: everything went back");

        // Shallow objects are still open and still work; a new deep object starts empty.
        scratch.BeginObject(8);
        Assert.AreEqual(DuplicateKeySetStatus.Success, scratch.SetAt(8).Add(WalkKit.Utf8("key0001"), out DuplicateKeyKind fresh));
        Assert.AreEqual(DuplicateKeyKind.None, fresh);
        scratch.Release();
        Assert.AreEqual(0, pool.OutstandingBytes);
    }

    /// <summary>Records the most bytes the pool had handed out at once.</summary>
    private sealed class RecordingPeakPool : System.Buffers.ArrayPool<byte>
    {
        private long _outstanding;

        public long PeakOutstanding { get; private set; }

        public override byte[] Rent(int minimumLength)
        {
            byte[] array = Shared.Rent(minimumLength);
            _outstanding += array.Length;
            PeakOutstanding = Math.Max(PeakOutstanding, _outstanding);
            return array;
        }

        public override void Return(byte[] array, bool clearArray = false)
        {
            _outstanding -= array.Length;
            Shared.Return(array, clearArray);
        }
    }
}
