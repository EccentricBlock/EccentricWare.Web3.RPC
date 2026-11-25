using System.Buffers;

namespace EccentricWare.Web3.RPC.Buffers;

/// <summary>
/// An <see cref="IBufferWriter{T}"/> over a buffer rented from an <see cref="RpcBufferPool"/> and charged to its budget
/// (§11.1). Reuse one writer across messages with <see cref="Reset"/>; dispose it to return the buffer.
/// </summary>
/// <remarks>
/// <para>
/// The writer rents nothing until the first <see cref="GetSpan"/> or <see cref="GetMemory"/>. When it grows, it rents
/// a buffer at least twice as large, copies the written bytes and returns the old buffer, which the pool clears.
/// The pool clears the bytes you passed to <see cref="Advance"/>; bytes you write into a span but never advance are
/// not cleared unless poisoning is on, so advance everything you write.
/// </para>
/// <para>
/// <see cref="IBufferWriter{T}"/> has no failure channel, so <see cref="GetSpan"/> and <see cref="GetMemory"/> throw
/// <see cref="InsufficientMemoryException"/> when the budget refuses the growth. The library's own writers check the
/// budget first and return <c>RpcWriteStatus.ResourceExhausted</c> instead.
/// </para>
/// <para>
/// One owner uses a writer at a time. <see cref="Dispose"/> alone is safe to call from several threads, and it returns
/// the buffer once however many times you call it. A writer you never dispose returns its buffer and budget charge
/// from its finaliser, so a leak cannot exhaust the budget for good.
/// </para>
/// </remarks>
public sealed class PooledBufferWriter : IBufferWriter<byte>, IDisposable
{
    private const int MinimumBufferLength = 256;

    private readonly RpcBufferPool _pool;
    private byte[] _buffer = [];
    private int _written;
    private int _disposed;

    /// <summary>Creates a writer that rents from <paramref name="pool"/>.</summary>
    /// <param name="pool">The pool that supplies and charges the buffer.</param>
    /// <exception cref="ArgumentNullException"><paramref name="pool"/> is <see langword="null"/>.</exception>
    public PooledBufferWriter(RpcBufferPool pool)
    {
        ArgumentNullException.ThrowIfNull(pool);
        _pool = pool;
    }

    /// <summary>
    /// Returns the buffer of a writer that was never disposed (§5.3 applies the same rule to envelope states).
    /// The runtime runs it once nothing references the writer, even if memory from <see cref="GetMemory"/> is still in
    /// use, so keep the writer reachable until any asynchronous use of that memory has finished.
    /// </summary>
    ~PooledBufferWriter()
    {
        try
        {
            ReleaseBuffer();
        }
#pragma warning disable CA1031 // An exception escaping a finaliser ends the process; a supplied pool's Return may throw.
        catch (Exception)
#pragma warning restore CA1031
        {
            // The budget charge is already released: RpcBufferPool.Return releases it in a finally block.
        }
    }

    /// <summary>The number of bytes written since construction or the last <see cref="Reset"/>.</summary>
    /// <exception cref="ObjectDisposedException">The writer is disposed.</exception>
    public int WrittenCount
    {
        get
        {
            ThrowIfDisposed();
            return _written;
        }
    }

    /// <summary>
    /// The bytes written so far. The span points into the pooled buffer: do not keep it past the next write,
    /// <see cref="Reset"/> or <see cref="Dispose"/>.
    /// </summary>
    /// <exception cref="ObjectDisposedException">The writer is disposed.</exception>
    public ReadOnlySpan<byte> WrittenSpan
    {
        get
        {
            ThrowIfDisposed();
            return _buffer.AsSpan(0, _written);
        }
    }

    /// <summary>The length of the rented buffer, for tests.</summary>
    internal int Capacity => _buffer.Length;

    /// <summary>Marks <paramref name="count"/> bytes of the last span or memory as written.</summary>
    /// <param name="count">The bytes written. Must not exceed the free space.</param>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="count"/> is negative or larger than the free space.</exception>
    /// <exception cref="ObjectDisposedException">The writer is disposed.</exception>
    public void Advance(int count)
    {
        ThrowIfDisposed();
        if ((uint)count > (uint)(_buffer.Length - _written))
        {
            throw new ArgumentOutOfRangeException(nameof(count), count, "The count must be from zero to the free space in the buffer.");
        }

        _written += count;
    }

    /// <summary>
    /// Returns writable memory of at least <paramref name="sizeHint"/> bytes, or at least 1 byte when it is 0.
    /// The memory does not keep the writer alive: keep the writer reachable until any asynchronous use of the memory has
    /// finished, or its finaliser may return the buffer to the pool while the memory is still in use.
    /// </summary>
    /// <param name="sizeHint">The minimum length needed.</param>
    /// <returns>Memory after the written bytes.</returns>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="sizeHint"/> is negative.</exception>
    /// <exception cref="InsufficientMemoryException">The pool's budget refused the growth, or the buffer would exceed 1 GiB.</exception>
    /// <exception cref="ObjectDisposedException">The writer is disposed.</exception>
    public Memory<byte> GetMemory(int sizeHint = 0)
    {
        EnsureFreeOrThrow(sizeHint);
        return _buffer.AsMemory(_written);
    }

    /// <summary>Returns a writable span of at least <paramref name="sizeHint"/> bytes, or at least 1 byte when it is 0.</summary>
    /// <param name="sizeHint">The minimum length needed.</param>
    /// <returns>A span after the written bytes.</returns>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="sizeHint"/> is negative.</exception>
    /// <exception cref="InsufficientMemoryException">The pool's budget refused the growth, or the buffer would exceed 1 GiB.</exception>
    /// <exception cref="ObjectDisposedException">The writer is disposed.</exception>
    public Span<byte> GetSpan(int sizeHint = 0)
    {
        EnsureFreeOrThrow(sizeHint);
        return _buffer.AsSpan(_written);
    }

    /// <summary>
    /// Sets the written count to 0 and keeps the buffer. When the pool clears on return, the written bytes are zeroed
    /// first, so the next message cannot see the last one.
    /// </summary>
    /// <exception cref="ObjectDisposedException">The writer is disposed.</exception>
    public void Reset()
    {
        ThrowIfDisposed();
        if (_pool.ClearOnReturn)
        {
            _buffer.AsSpan(0, _written).Clear();
        }

        _written = 0;
    }

    /// <summary>Returns the buffer to the pool. Later calls do nothing; every other member then throws.</summary>
    public void Dispose()
    {
        ReleaseBuffer();
        GC.SuppressFinalize(this);
    }

    /// <summary>
    /// The library writers' path: returns a span of at least <paramref name="sizeHint"/> bytes (1 when 0), or
    /// <see langword="false"/> when the budget refuses the growth. A refusal leaves the written bytes in place.
    /// </summary>
    /// <param name="sizeHint">The minimum length needed. Zero or a negative value asks for at least 1 byte.</param>
    /// <param name="span">The writable span, or empty on refusal.</param>
    /// <returns><see langword="true"/> when the span has room.</returns>
    /// <exception cref="ObjectDisposedException">The writer is disposed.</exception>
    internal bool TryGetSpan(int sizeHint, out Span<byte> span)
    {
        ThrowIfDisposed();
        if (!TryEnsureFree(sizeHint))
        {
            span = default;
            return false;
        }

        span = _buffer.AsSpan(_written);
        return true;
    }

    private void EnsureFreeOrThrow(int sizeHint)
    {
        ThrowIfDisposed();
        ArgumentOutOfRangeException.ThrowIfNegative(sizeHint);
        if (!TryEnsureFree(sizeHint))
        {
            throw new InsufficientMemoryException("The RpcBufferPool budget refused to grow the PooledBufferWriter buffer.");
        }
    }

    private bool TryEnsureFree(int sizeHint)
    {
        int needed = Math.Max(sizeHint, 1);
        if (needed <= _buffer.Length - _written)
        {
            return true;
        }

        // Written in this order so the sum cannot overflow int.
        if (needed > RpcBufferPool.MaxBufferLength - _written)
        {
            return false;
        }

        int required = _written + needed;
        int doubled = (int)Math.Min((long)_buffer.Length * 2, RpcBufferPool.MaxBufferLength);
        int target = Math.Max(Math.Max(required, doubled), MinimumBufferLength);
        if (!_pool.TryRent(target, out byte[]? grown))
        {
            return false;
        }

        _buffer.AsSpan(0, _written).CopyTo(grown);
        byte[] old = _buffer;
        _buffer = grown;
        _pool.Return(old, _written);
        return true;
    }

    private void ReleaseBuffer()
    {
        // Interlocked.Exchange is atomic, so exactly one caller, on any thread or the finaliser, sees 0 and returns the buffer.
        if (Interlocked.Exchange(ref _disposed, 1) != 0)
        {
            return;
        }

        byte[] buffer = _buffer;
        int written = _written;
        _buffer = [];
        _written = 0;

        // A constructor that threw leaves _pool null and the buffer empty, and the finaliser still runs.
        if (buffer.Length != 0)
        {
            _pool.Return(buffer, written);
        }
    }

    private void ThrowIfDisposed() => ObjectDisposedException.ThrowIf(_disposed != 0, this);
}
