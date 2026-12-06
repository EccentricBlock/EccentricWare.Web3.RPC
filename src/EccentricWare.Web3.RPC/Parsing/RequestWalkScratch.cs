using System.Diagnostics;
using EccentricWare.Web3.RPC.Buffers;

namespace EccentricWare.Web3.RPC.Parsing;

/// <summary>
/// Reusable working storage for <see cref="RpcRequestWalk"/>, kept on a pooled <see cref="EnvelopeState"/> so a warm
/// state walks without allocating (§5.7). It holds the duplicate-key storage and one member counter per object depth
/// (§6.3: per-envelope pooled scratch indexed by depth), the key-matching buffer, and two tokeniser depth stacks.
/// </summary>
/// <remarks>
/// <para>
/// The main reader and the deferred <c>params</c> reader each get their own depth stack, so two live readers never
/// share deep scratch (tokeniser scratch rule).
/// </para>
/// <para>
/// <b>Duplicate sets and the budget (§5.5).</b> Each object depth below <see cref="BaselineDepths"/> gets its own
/// <see cref="DuplicateKeySet"/>, created on first use, with a <see cref="DuplicateKeySet.BaselineBytes"/> baseline
/// that is not charged to the budget. Every deeper object shares one set without a baseline, as a stack of frames
/// (<see cref="DuplicateKeySet.PushFrame"/> at <c>{</c>, <see cref="DuplicateKeySet.PopFrame"/> at <c>}</c>), so all
/// of its storage is rented from the state's <see cref="RpcBufferPool"/> and a refusal becomes <c>ArenaExhausted</c>.
/// The unbudgeted key storage a state keeps is therefore at most <see cref="MaxBaselineBytes"/>, however deep the
/// payload nests. What still grows with the configured <c>MaxDepth</c> is bookkeeping sized once by
/// <see cref="Prepare"/>: a member counter, an overflow marker and a frame mark per depth (about 21 bytes each), and
/// the depth stacks (one bit per depth).
/// </para>
/// <para>
/// The shared deep set keeps its rented storage while any deep object is open and returns it when the outermost one
/// (depth <see cref="BaselineDepths"/>) closes. <see cref="Release"/> returns all rented storage; the walk calls it
/// before it returns. Not thread-safe: one walk uses it at a time.
/// </para>
/// </remarks>
internal sealed class RequestWalkScratch
{
    /// <summary>
    /// The object depths, from 0, that get their own duplicate set with an unbudgeted baseline. 8 covers the envelope and
    /// the params nesting of ordinary EVM calls, so a typical request rents nothing for its keys, and it bounds the
    /// unbudgeted storage to <see cref="MaxBaselineBytes"/>.
    /// </summary>
    internal const int BaselineDepths = 8;

    /// <summary>The most unbudgeted duplicate-key storage a scratch holds: <see cref="BaselineDepths"/> baselines.</summary>
    internal const int MaxBaselineBytes = BaselineDepths * DuplicateKeySet.BaselineBytes;

    private readonly RpcBufferPool _pool;
    private readonly DuplicateKeySet?[] _sets = new DuplicateKeySet?[BaselineDepths];
    private DuplicateKeySet? _deepSet;
    private DuplicateKeyFrame[] _deepFrames = [];
    private int[] _members = [];
    private bool[] _overflow = [];
    private ulong[] _mainDepth = [];
    private ulong[] _deferredDepth = [];
    private int _highestSet = -1;
    private int[] _idTable = [];
    private int[] _idHashes = [];
    private int _idTableUsed;
    private int _idHashesUsed;

    /// <summary>Creates empty scratch that charges <paramref name="pool"/>.</summary>
    /// <param name="pool">The state's pool.</param>
    internal RequestWalkScratch(RpcBufferPool pool)
    {
        _pool = pool;
    }

    /// <summary>Buffer for <see cref="JsonKeyMatcher.Match"/> and short unescapes: <see cref="JsonKeyMatcher.MaxScratchLength"/> bytes.</summary>
    internal byte[] KeyScratch { get; } = new byte[JsonKeyMatcher.MaxScratchLength];

    /// <summary>The main reader's deep depth stack.</summary>
    internal Span<ulong> MainDepthStack => _mainDepth;

    /// <summary>The deferred <c>params</c> reader's deep depth stack, never shared with the main reader.</summary>
    internal Span<ulong> DeferredDepthStack => _deferredDepth;

    /// <summary>Sizes the per-depth tables and depth stacks for <paramref name="maxDepth"/>. Allocates only when they grow.</summary>
    /// <param name="maxDepth">The walk's depth limit.</param>
    internal void Prepare(int maxDepth)
    {
        int depth = Math.Clamp(maxDepth, 1, JsonTokenizer.MaxDepthCeiling);
        if (_members.Length < depth)
        {
            Array.Resize(ref _members, depth);
            Array.Resize(ref _overflow, depth);
        }

        int deepDepths = depth - BaselineDepths;
        if (_deepFrames.Length < deepDepths)
        {
            _deepFrames = new DuplicateKeyFrame[deepDepths];
        }

        int words = JsonTokenizer.DepthScratchLength(depth);
        if (_mainDepth.Length < words)
        {
            _mainDepth = new ulong[words];
            _deferredDepth = new ulong[words];
        }
    }

    /// <summary>
    /// Starts an object whose <c>{</c> is at <paramref name="depth"/>: zero its member count and empty its set, or push
    /// a frame on the shared deep set.
    /// </summary>
    /// <param name="depth">The object's depth, below the prepared limit.</param>
    internal void BeginObject(int depth)
    {
        _members[depth] = 0;
        _overflow[depth] = false;
        if (depth < BaselineDepths)
        {
            _sets[depth]?.Reset();
            return;
        }

        _deepFrames[depth - BaselineDepths] = DeepSet.PushFrame();
    }

    /// <summary>
    /// Ends the object at <paramref name="depth"/>: returns its set's rented storage early, or pops its frame from the
    /// shared deep set. When the outermost deep object closes, the deep set's rented storage goes back too, so a
    /// closed deep object does not keep budget from the rest of the walk. The walk ends objects in the reverse order
    /// it began them.
    /// </summary>
    /// <param name="depth">The object's depth.</param>
    internal void EndObject(int depth)
    {
        if (depth < BaselineDepths)
        {
            _sets[depth]?.Reset();
            return;
        }

        DuplicateKeySet? deep = _deepSet;
        if (deep is not null)
        {
            deep.PopFrame(in _deepFrames[depth - BaselineDepths]);
            if (deep.FrameDepth == 0)
            {
                deep.Reset();
            }
        }
    }

    /// <summary>Counts one member of the object at <paramref name="depth"/>.</summary>
    /// <param name="depth">The object's depth.</param>
    /// <returns>The member's 1-based position in its object.</returns>
    internal int CountMember(int depth) => ++_members[depth];

    /// <summary>Whether the object at <paramref name="depth"/> has passed <c>MaxMembersPerObject</c>.</summary>
    /// <param name="depth">The object's depth.</param>
    /// <returns>The overflow marker.</returns>
    internal ref bool Overflow(int depth) => ref _overflow[depth];

    /// <summary>
    /// Returns the duplicate set for the innermost open object, at <paramref name="depth"/>: its own set below
    /// <see cref="BaselineDepths"/>, created on first use, otherwise the shared deep set, whose current frame is that object's.
    /// </summary>
    /// <param name="depth">The object's depth.</param>
    /// <returns>The set.</returns>
    internal DuplicateKeySet SetAt(int depth)
    {
        if (depth >= BaselineDepths)
        {
            DuplicateKeySet deep = DeepSet;
            Debug.Assert(deep.FrameDepth == depth - BaselineDepths + 1, "Keys go to the innermost open object, whose frame is on top.");
            return deep;
        }

        _highestSet = Math.Max(_highestSet, depth);
        return _sets[depth] ??= new DuplicateKeySet(_pool);
    }

    /// <summary>The unbudgeted baseline bytes of every duplicate set this scratch holds, for the §5.5 bound tests.</summary>
    internal long BaselineBytes
    {
        get
        {
            long total = _deepSet?.BaselineLength ?? 0;
            foreach (DuplicateKeySet? set in _sets)
            {
                total += set?.BaselineLength ?? 0;
            }

            return total;
        }
    }

    /// <summary>The number of duplicate sets this scratch holds, for the §5.5 bound tests.</summary>
    internal int SetCount => _sets.Count(static set => set is not null) + (_deepSet is null ? 0 : 1);

    private DuplicateKeySet DeepSet => _deepSet ??= DuplicateKeySet.CreateWithoutBaseline(_pool);

    /// <summary>The id table and hash storage as they stand, for hygiene tests (§5.5).</summary>
    internal (int[] Table, int[] Hashes) IdStorage => (_idTable, _idHashes);

    /// <summary>The batch id hash table (<see cref="BatchIds"/>), cleared. Allocates only when it grows.</summary>
    /// <param name="size">The table size, a power of two.</param>
    /// <returns>A zeroed table of exactly <paramref name="size"/> slots.</returns>
    internal Span<int> IdTable(int size)
    {
        if (_idTable.Length < size)
        {
            _idTable = new int[size];
        }

        _idTableUsed = Math.Max(_idTableUsed, size);
        Span<int> table = _idTable.AsSpan(0, size);
        table.Clear();
        return table;
    }

    /// <summary>One hash slot per batch message (<see cref="BatchIds"/>). Allocates only when it grows.</summary>
    /// <param name="count">The message count.</param>
    /// <returns><paramref name="count"/> slots; only slots of stored ids are read.</returns>
    internal Span<int> IdHashes(int count)
    {
        if (_idHashes.Length < count)
        {
            _idHashes = new int[count];
        }

        _idHashesUsed = Math.Max(_idHashesUsed, count);
        return _idHashes.AsSpan(0, count);
    }

    /// <summary>Empties every set the walk touched, returning rented storage to the pool.</summary>
    internal void Release()
    {
        for (int i = 0; i <= _highestSet; i++)
        {
            _sets[i]?.Reset();
        }

        _highestSet = -1;
        _deepSet?.Reset();

        // Keys, jsonrpc values and id hashes pass through here; leave nothing from this request on the pooled state (§5.5).
        KeyScratch.AsSpan().Clear();
        _idTable.AsSpan(0, _idTableUsed).Clear();
        _idHashes.AsSpan(0, _idHashesUsed).Clear();
        _idTableUsed = 0;
        _idHashesUsed = 0;
    }
}
