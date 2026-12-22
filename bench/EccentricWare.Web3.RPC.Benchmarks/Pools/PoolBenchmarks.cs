using BenchmarkDotNet.Attributes;
using EccentricWare.Web3.RPC.Benchmarks.Parser;
using EccentricWare.Web3.RPC.Buffers;
using EccentricWare.Web3.RPC.Methods;
using EccentricWare.Web3.RPC.Parsing;

namespace EccentricWare.Web3.RPC.Benchmarks.Pools;

/// <summary>
/// The pool hot paths (§5.3, §5.5): one envelope-state cycle (rent, issue, dispose, return), one small-buffer rent and
/// return, and one large-buffer rent and return, single-threaded and with every core contending. The contended rows
/// report the time per operation on each thread, so they compare directly with the single-threaded rows; a span parse
/// of <c>eth_call</c> per thread shows the contention at a realistic rate. <see cref="GapNs"/> adds a busy-wait between
/// operations, so a tight loop (0) can be told apart from contention with realistic work between pool calls (1,500 ns);
/// the gap is included in the reported time.
/// </summary>
[Config(typeof(ParserBenchmarkConfig))]
public class PoolBenchmarks : IDisposable
{
    private const int OpsPerThread = 2_000;
    private static readonly RpcParseContext Context = new(RpcProtocol.Evm, RpcTransportKind.Http, ExchangeId: 1);

    private RpcBufferPool _pool = null!;
    private RpcParser _parser = null!;
    private byte[] _call = [];
    private ThreadGang? _gang;

    /// <summary>1 runs on the benchmark thread; more runs that many dedicated threads at once.</summary>
    [Params(1, 16)]
    public int Threads { get; set; }

    /// <summary>Busy-wait after each operation, in nanoseconds: 0 for a tight loop, 1,500 for realistic work in between.</summary>
    [Params(0, 1500)]
    public int GapNs { get; set; }

    private long _gapTicks;

    [GlobalSetup]
    public void Setup()
    {
        _pool = new RpcBufferPool(largeBufferRetention: 32, clearOnReturn: false);
        if (!new RpcOptions.Builder().UsePool(_pool).TryBuild(out RpcOptions? options, out IReadOnlyList<string> errors))
        {
            throw new InvalidOperationException(string.Join(" ", errors));
        }

        _parser = new RpcParser(options, new RpcMethodRegistryBuilder().Build());
        _call = Tokeniser.TokeniserPayloads.Get(Tokeniser.TokeniserValidPayload.EthCall);
        _gang = Threads > 1 ? new ThreadGang(Threads) : null;
        _gapTicks = GapNs * System.Diagnostics.Stopwatch.Frequency / 1_000_000_000;
    }

    public void Dispose()
    {
        _gang?.Dispose();
        GC.SuppressFinalize(this);
    }

    /// <summary>Rent a state, issue a handle, dispose it (release and return to the pool).</summary>
    [Benchmark(OperationsPerInvoke = OpsPerThread)]
    public void StateCycle() => Run(static b =>
    {
        for (int i = 0; i < OpsPerThread; i++)
        {
            EnvelopeState state = EnvelopeState.Rent(b._pool, RpcDirection.ClientToServer, in Context, 1 << 20);
            state.CreateEnvelope().Dispose();
            b.Gap();
        }
    });

    /// <summary>Rent and return a 16 KiB buffer (the stream's first buffer).</summary>
    [Benchmark(OperationsPerInvoke = OpsPerThread)]
    public void SmallBufferCycle() => Run(static b =>
    {
        for (int i = 0; i < OpsPerThread; i++)
        {
            if (b._pool.TryRent(16 * 1024, out byte[]? array))
            {
                b._pool.Return(array, 0);
            }

            b.Gap();
        }
    });

    /// <summary>Rent and return a 4 MiB buffer from the bounded large-buffer pool.</summary>
    [Benchmark(OperationsPerInvoke = OpsPerThread)]
    public void LargeBufferCycle() => Run(static b =>
    {
        for (int i = 0; i < OpsPerThread; i++)
        {
            if (b._pool.TryRent(4 * 1024 * 1024, out byte[]? array))
            {
                b._pool.Return(array, 0);
            }

            b.Gap();
        }
    });

    /// <summary>Span parse of the 412 B <c>eth_call</c>, then dispose.</summary>
    [Benchmark(OperationsPerInvoke = OpsPerThread)]
    public void ParseEthCall() => Run(static b =>
    {
        for (int i = 0; i < OpsPerThread; i++)
        {
            b._parser.TryParseRequest(b._call, in Context, out RpcEnvelope envelope, out _);
            envelope.Dispose();
            b.Gap();
        }
    });

    private void Gap()
    {
        if (_gapTicks == 0)
        {
            return;
        }

        long until = System.Diagnostics.Stopwatch.GetTimestamp() + _gapTicks;
        while (System.Diagnostics.Stopwatch.GetTimestamp() < until)
        {
        }
    }

    private void Run(Action<PoolBenchmarks> body)
    {
        if (_gang is null)
        {
            body(this);
        }
        else
        {
            _gang.Run(body, this);
        }
    }

    /// <summary>Dedicated threads that run one body each per call, started together by a barrier.</summary>
    private sealed class ThreadGang : IDisposable
    {
        private readonly Thread[] _threads;
        private readonly Barrier _start;
        private readonly Barrier _done;
        private Action<PoolBenchmarks>? _body;
        private PoolBenchmarks? _target;
        private volatile bool _stopping;

        public ThreadGang(int count)
        {
            _start = new Barrier(count + 1);
            _done = new Barrier(count + 1);
            _threads = new Thread[count];
            for (int i = 0; i < count; i++)
            {
                _threads[i] = new Thread(Loop) { IsBackground = true };
                _threads[i].Start();
            }
        }

        public void Run(Action<PoolBenchmarks> body, PoolBenchmarks target)
        {
            _body = body;
            _target = target;
            _start.SignalAndWait();
            _done.SignalAndWait();
        }

        public void Dispose()
        {
            _stopping = true;
            _start.SignalAndWait();
            foreach (Thread thread in _threads)
            {
                thread.Join();
            }

            _start.Dispose();
            _done.Dispose();
        }

        private void Loop()
        {
            while (true)
            {
                _start.SignalAndWait();
                if (_stopping)
                {
                    return;
                }

                _body!(_target!);
                _done.SignalAndWait();
            }
        }
    }
}

/// <summary>
/// The §18 parse rows the pools sit under (Strict): <c>eth_blockNumber</c>, <c>eth_call</c>, a batch of 100 and the
/// 4 MiB raw transaction, through every entry point, against the reader-walk baseline. A subset of
/// <see cref="RequestParseBenchmarks"/> with the same job, so before-and-after runs of pool changes stay short.
/// </summary>
[Config(typeof(ParserBenchmarkConfig))]
public class PoolPathParseBenchmarks : IDisposable
{
    private static readonly RpcParseContext Context = new(RpcProtocol.Evm, RpcTransportKind.Http, ExchangeId: 1);

    private byte[] _payload = [];
    private ReadOnlyMemory<byte> _memory;
    private MemoryStream _stream = new();
    private RpcParser _parser = null!;

    [Params(Tokeniser.TokeniserValidPayload.EthBlockNumber, Tokeniser.TokeniserValidPayload.EthCall, Tokeniser.TokeniserValidPayload.Batch100, Tokeniser.TokeniserValidPayload.RawTx4MiB)]
    public Tokeniser.TokeniserValidPayload Payload { get; set; }

    [GlobalSetup]
    public void Setup()
    {
        _payload = Tokeniser.TokeniserPayloads.Get(Payload);
        _memory = _payload;
        _stream.Dispose();
        _stream = new MemoryStream(_payload, writable: false);
        if (!new RpcOptions.Builder().UsePool(new RpcBufferPool()).TryBuild(out RpcOptions? options, out IReadOnlyList<string> errors))
        {
            throw new InvalidOperationException(string.Join(" ", errors));
        }

        _parser = new RpcParser(options, new RpcMethodRegistryBuilder().Build());
        int expected = Tokeniser.TokeniserPayloads.ExpectedMessages(Payload);
        ParseGuard.Expect($"{Payload} span", Span(), expected);
        ParseGuard.Expect($"{Payload} borrowed", Borrowed(), expected);
        ParseGuard.Expect($"{Payload} stream", StreamAsync(), expected);
    }

    public void Dispose()
    {
        _stream.Dispose();
        GC.SuppressFinalize(this);
    }

    [Benchmark(Baseline = true)]
    public int ReaderWalk() => Baselines.BaselineChecks.Walk(_payload);

    [Benchmark]
    public int Span()
    {
        _parser.TryParseRequest(_payload, in Context, out RpcEnvelope envelope, out _);
        int count = envelope.Count;
        envelope.Dispose();
        return count;
    }

    [Benchmark]
    public int Borrowed()
    {
        _parser.TryParseRequestBorrowed(_memory, in Context, out RpcEnvelope envelope, out _);
        int count = envelope.Count;
        envelope.Dispose();
        return count;
    }

    [Benchmark]
    public int StreamAsync()
    {
        _stream.Position = 0;
        ValueTask<RpcParseResult> read = _parser.ParseRequestAsync(_stream, _payload.Length, Context, CancellationToken.None);
        RpcParseResult result = read.IsCompletedSuccessfully ? read.Result : read.AsTask().GetAwaiter().GetResult();
        int count = result.Envelope.Count;
        result.Envelope.Dispose();
        return count;
    }
}
