using EccentricWare.Web3.RPC.Buffers;

namespace EccentricWare.Web3.RPC.Parsing;

/// <summary>
/// Reusable working storage for <see cref="RpcRequestWalk"/>, kept on a pooled <see cref="EnvelopeState"/> so a warm
/// state walks without allocating (§5.7). It holds one <see cref="DuplicateKeySet"/> and one member counter per object
/// depth (§6.3: per-envelope pooled scratch indexed by depth), the key-matching buffer, and two tokeniser depth stacks.
/// </summary>
/// <remarks>
/// The main reader and the deferred <c>params</c> reader each get their own depth stack, so two live readers never
/// share deep scratch (tokeniser scratch rule). Duplicate sets are created on first use at each depth and charge the
/// state's <see cref="RpcBufferPool"/> for storage beyond their baseline. <see cref="Release"/> returns that storage;
/// the walk calls it before it returns. Not thread-safe: one walk uses it at a time.
/// </remarks>
internal sealed class RequestWalkScratch
{
    private readonly RpcBufferPool _pool;
    private DuplicateKeySet?[] _sets = [];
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
            Array.Resize(ref _sets, depth);
            Array.Resize(ref _members, depth);
            Array.Resize(ref _overflow, depth);
        }

        int words = JsonTokenizer.DepthScratchLength(depth);
        if (_mainDepth.Length < words)
        {
            _mainDepth = new ulong[words];
            _deferredDepth = new ulong[words];
        }
    }

    /// <summary>Starts an object whose <c>{</c> is at <paramref name="depth"/>: zero its member count and empty its set.</summary>
    /// <param name="depth">The object's depth, below the prepared limit.</param>
    internal void BeginObject(int depth)
    {
        _members[depth] = 0;
        _overflow[depth] = false;
        _sets[depth]?.Reset();
    }

    /// <summary>Ends the object at <paramref name="depth"/>, returning its set's rented storage early.</summary>
    /// <param name="depth">The object's depth.</param>
    internal void EndObject(int depth) => _sets[depth]?.Reset();

    /// <summary>Counts one member of the object at <paramref name="depth"/>.</summary>
    /// <param name="depth">The object's depth.</param>
    /// <returns>The member's 1-based position in its object.</returns>
    internal int CountMember(int depth) => ++_members[depth];

    /// <summary>Whether the object at <paramref name="depth"/> has passed <c>MaxMembersPerObject</c>.</summary>
    /// <param name="depth">The object's depth.</param>
    /// <returns>The overflow marker.</returns>
    internal ref bool Overflow(int depth) => ref _overflow[depth];

    /// <summary>Returns the duplicate set for the object at <paramref name="depth"/>, creating it on first use.</summary>
    /// <param name="depth">The object's depth.</param>
    /// <returns>The set.</returns>
    internal DuplicateKeySet SetAt(int depth)
    {
        _highestSet = Math.Max(_highestSet, depth);
        return _sets[depth] ??= new DuplicateKeySet(_pool);
    }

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

        // Keys, jsonrpc values and id hashes pass through here; leave nothing from this request on the pooled state (§5.5).
        KeyScratch.AsSpan().Clear();
        _idTable.AsSpan(0, _idTableUsed).Clear();
        _idHashes.AsSpan(0, _idHashesUsed).Clear();
        _idTableUsed = 0;
        _idHashesUsed = 0;
    }
}
