using System.Diagnostics.Tracing;
using System.Text;
using System.Text.Json;
using EccentricWare.Web3.DataTypes;
using EccentricWare.Web3.RPC;
using EccentricWare.Web3.RPC.Methods;
using EccentricWare.Web3.RPC.Parsing;
using EccentricWare.Web3.RPC.Writing;

// Native AOT smoke (spec G7, R9, U12). The published native binary drives the real library: it parses a request and
// a batch with RpcParser, reads methods and ids, writes rejections with RpcErrorWriter and disposes every envelope.
// Any unexpected result exits 1. The csproj roots both assemblies whole; see its comment for the EF Core converters
// that AOT analysis cannot cover.
// RpcParseResult is checked through Status and Envelope.IsValid only, so a rename of its convenience members does
// not break this app.
int failures = 0;

void Check(bool condition, string what)
{
    Console.WriteLine($"{(condition ? "ok  " : "FAIL")} {what}");
    if (!condition)
    {
        failures++;
    }
}

static string Utf8(ReadOnlySpan<byte> bytes) => Encoding.UTF8.GetString(bytes);

RpcParser parser = new(RpcOptions.Default, new RpcMethodRegistryBuilder().Build());
RpcParseContext context = new(RpcProtocol.Evm, RpcTransportKind.Http);

// A valid single request: parsed, read, and not rejected.
RpcParseStatus single = parser.TryParseRequest(
    """{"jsonrpc":"2.0","id":7,"method":"eth_blockNumber","params":[]}"""u8, in context, out RpcEnvelope request, out _);
using (request)
{
    Check(single == RpcParseStatus.Success, $"single request: status {single}");
    Check(request.IsValid && !request.IsBatch && request.Count == 1, "single request: one valid message");
    if (request.IsValid && request.Count == 1)
    {
        Check(request[0].Status == RpcMessageStatus.Success && request[0].Kind == RpcMessageKind.Request, "single request: message is a valid Request");
        Check(Utf8(request.GetMethodName(0)) == "eth_blockNumber", "single request: method eth_blockNumber");
        Check(request.TryGetIdInt64(0, out long id) && id == 7 && Utf8(request.GetIdToken(0)) == "7", "single request: id 7");

        CheckRejection(request, single, expectRejected: false, expectedBody: string.Empty, expectedHttp: 0, "single request");
    }
}

// A valid batch through the asynchronous stream entry point, which returns an RpcParseResult.
byte[] batchBytes = """[{"jsonrpc":"2.0","id":1,"method":"eth_chainId"},{"jsonrpc":"2.0","id":"b","method":"net_version","params":[]}]"""u8.ToArray();
RpcParseResult batch;
using (MemoryStream body = new(batchBytes))
{
    batch = await parser.ParseRequestAsync(body, batchBytes.Length, context, CancellationToken.None).ConfigureAwait(false);
}

using (RpcEnvelope envelope = batch.Envelope)
{
    Check(batch.Status == RpcParseStatus.Success, $"batch: status {batch.Status}");
    Check(envelope.IsValid && envelope.IsBatch && envelope.Count == 2, "batch: two valid messages");
    if (envelope.IsValid && envelope.Count == 2)
    {
        Check(envelope[0].Status == RpcMessageStatus.Success && envelope[1].Status == RpcMessageStatus.Success, "batch: both messages valid");
        Check(Utf8(envelope.GetMethodName(0)) == "eth_chainId" && Utf8(envelope.GetMethodName(1)) == "net_version", "batch: methods");
        Check(Utf8(envelope.GetIdToken(0)) == "1" && Utf8(envelope.GetIdToken(1)) == "\"b\"", "batch: ids 1 and \"b\"");
    }
}

// An invalid request (no method, which every profile rejects): the error object echoes its id.
RpcParseStatus invalid = parser.TryParseRequest("""{"jsonrpc":"2.0","id":9}"""u8, in context, out RpcEnvelope invalidRequest, out _);
using (invalidRequest)
{
    Check(invalid == RpcParseStatus.Success && invalidRequest.IsValid && invalidRequest.Count == 1, $"invalid request: payload status {invalid}, one message");
    if (invalidRequest.IsValid && invalidRequest.Count == 1)
    {
        Check(invalidRequest[0].Status == RpcMessageStatus.MissingMethod, $"invalid request: message status {invalidRequest[0].Status}");
        string message = Utf8(RpcErrorMapping.Default.GetMessageUtf8(RpcMessageStatus.MissingMethod, inMemberName: false));
        CheckRejection(
            invalidRequest,
            invalid,
            expectRejected: true,
            expectedBody: $$$"""{"jsonrpc":"2.0","id":9,"error":{"code":-32600,"message":"{{{message}}}"}}""",
            expectedHttp: 200,
            "invalid request");
    }
}

// Malformed JSON: a payload-level parse error answered with id null.
RpcParseStatus malformed = parser.TryParseRequest("""{"jsonrpc":"2.0","id":1,"method":"m",}"""u8, in context, out RpcEnvelope malformedRequest, out _);
using (malformedRequest)
{
    Check(malformed == RpcParseStatus.InvalidJson, $"malformed JSON: status {malformed}");
    string message = Utf8(RpcErrorMapping.Default.GetMessageUtf8(RpcParseStatus.InvalidJson));
    CheckRejection(
        malformedRequest,
        malformed,
        expectRejected: true,
        expectedBody: $$$"""{"jsonrpc":"2.0","id":null,"error":{"code":-32700,"message":"{{{message}}}"}}""",
        expectedHttp: 400,
        "malformed JSON");
}

// Spec U12. EventSource.IsSupported is internal; it reads this feature switch and
// defaults to true when the switch is absent. Native AOT sets it from EventSourceSupport.
const string EventSourceSwitch = "System.Diagnostics.Tracing.EventSource.IsSupported";
bool switchSet = AppContext.TryGetSwitch(EventSourceSwitch, out bool switchValue);
bool isSupported = !switchSet || switchValue;
Console.WriteLine($"{EventSourceSwitch} switch set: {switchSet}, value: {switchValue}");
Console.WriteLine($"EventSource.IsSupported (effective): {isSupported}");

// Behavioural check: a listener sees the runtime's built-in event sources only when supported.
using (SourceCountingListener listener = new())
{
    Console.WriteLine($"EventSources seen by an EventListener: {listener.SourceCount}");
}

// §5.7 under Native AOT: after warm-up, span and stream parses with disposal allocate nothing on this thread (the
// state pool, the default small pool and the kept tables). Measured in a no-GC region, so a collection cannot skew the
// per-thread counter.
byte[] call = """{"jsonrpc":"2.0","id":1,"method":"eth_call","params":[{"to":"0x0000000000000000000000000000000000000001","data":"0x70a08231"},"latest"]}"""u8.ToArray();
byte[] batch100 = Encoding.UTF8.GetBytes("[" + string.Join(",", Enumerable.Range(0, 100).Select(i => $$"""{"jsonrpc":"2.0","id":{{i}},"method":"eth_getBalance","params":["0x0000000000000000000000000000000000000001","latest"]}""")) + "]");
using MemoryStream callStream = new(call, writable: false);
void SteadyParses(int iterations)
{
    for (int i = 0; i < iterations; i++)
    {
        parser.TryParseRequest(call, in context, out RpcEnvelope a, out _);
        a.Dispose();
        parser.TryParseRequest(batch100, in context, out RpcEnvelope b, out _);
        b.Dispose();
        callStream.Position = 0;
        ValueTask<RpcParseResult> read = parser.ParseRequestAsync(callStream, call.Length, context, CancellationToken.None);
        if (!read.IsCompletedSuccessfully)
        {
            throw new InvalidOperationException("a memory stream read completes synchronously");
        }

        read.Result.Envelope.Dispose();
    }
}

SteadyParses(500);

// The process's first 64 MiB no-GC region reports a fixed few KB (5,672 B on .NET 10.0.15) even though every later
// window of the same work reads 0 B: one-time runtime set-up, not the library. One full window is measured and
// discarded first, so the asserted window is exact.
long steadyBytes = -1;
for (int window = 0; window < 2; window++)
{
    if (GC.TryStartNoGCRegion(64L << 20))
    {
        long before = GC.GetAllocatedBytesForCurrentThread();
        SteadyParses(2_000);
        steadyBytes = GC.GetAllocatedBytesForCurrentThread() - before;
        GC.EndNoGCRegion();
    }
    else
    {
        steadyBytes = -1;
    }
}

Check(steadyBytes == 0, $"steady state: span, batch and stream parses allocate {steadyBytes} B (0 expected)");

// The one-time cost a first contended wait has under Native AOT, where Monitor is built on Lock: reported for the docs
// (StreamReadOperation._gate is a monitor), not asserted.
Console.WriteLine($"first contended wait: Monitor {FirstContendedWaitBytes(new object())} B, Lock {FirstContendedWaitBytes(null)} B; second Monitor wait {SecondMonitorWaitBytes()} B");

// The runtime behaviours EnvelopeState's resurrection guard rests on, under Native AOT. The finaliser thread is held
// inside a blocker's finaliser, so a collected target's finaliser can only be queued: (1) its short weak reference is
// already cleared, and (2) SuppressFinalize on it (reached through a long weak reference) stops the queued finaliser.
(bool shortCleared, bool queuedFinaliserRan) = CheckFinaliserAssumptions();
Check(shortCleared, "runtime: a short weak reference is cleared when its target's finaliser is queued");
Check(!queuedFinaliserRan, "runtime: SuppressFinalize stops an already-queued finaliser");

// DataTypes is rooted whole in the csproj; this call proves its code runs under AOT too.
Check(uint256.TryParse("0x1a", null, out uint256 value) && (ulong)value == 26UL, "DataTypes: uint256 parses 0x1a");

Console.WriteLine(failures == 0 ? "AOT smoke passed." : $"AOT smoke failed: {failures} check(s).");
return failures == 0 ? 0 : 1;

// Writes the rejection for a parse and checks the write status, the outcome, the HTTP status, the exact body and that
// the body is valid JSON.
void CheckRejection(RpcEnvelope envelope, RpcParseStatus status, bool expectRejected, string expectedBody, int expectedHttp, string what)
{
    System.Buffers.ArrayBufferWriter<byte> output = new();
    RpcWriteStatus written = RpcErrorWriter.TryWriteRejection(envelope, status, RpcErrorMapping.Default, output, out bool rejected, out int httpStatus);
    string bodyText = Utf8(output.WrittenSpan);
    Check(written == RpcWriteStatus.Success, $"{what}: write status {written}");
    Check(rejected == expectRejected && httpStatus == expectedHttp, $"{what}: rejected {rejected}, HTTP {httpStatus}");
    Check(bodyText == expectedBody, $"{what}: body {bodyText}");
    if (bodyText.Length > 0)
    {
        bool validJson;
        try
        {
            using JsonDocument document = JsonDocument.Parse(output.WrittenMemory);
            validJson = document.RootElement.ValueKind == JsonValueKind.Object;
        }
        catch (JsonException)
        {
            validJson = false;
        }

        Check(validJson, $"{what}: body is one JSON object");
    }
}

static (bool ShortCleared, bool QueuedFinaliserRan) CheckFinaliserAssumptions()
{
    using ManualResetEventSlim entered = new();
    using ManualResetEventSlim release = new();
    MakeBlocker(entered, release);
    GC.Collect();
    if (!entered.Wait(TimeSpan.FromSeconds(10)))
    {
        return (false, true);
    }

    bool shortCleared;
    try
    {
        (WeakReference shortRef, WeakReference longRef) = MakeTarget();
        GC.Collect();
        shortCleared = shortRef.Target is null;
        object? queued = longRef.Target;
        if (queued is null)
        {
            return (shortCleared, true);
        }

#pragma warning disable CA1816 // Deliberately suppresses another object's queued finaliser: the behaviour under test.
        GC.SuppressFinalize(queued);
#pragma warning restore CA1816
    }
    finally
    {
        release.Set();
    }

    GC.WaitForPendingFinalizers();
    return (shortCleared, FinalisableTarget.Finalised);
}

[System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.NoInlining)]
static void MakeBlocker(ManualResetEventSlim entered, ManualResetEventSlim release) => _ = new FinaliserBlocker(entered, release);

[System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.NoInlining)]
static (WeakReference Short, WeakReference Long) MakeTarget()
{
    FinalisableTarget target = new();
    return (new WeakReference(target, trackResurrection: false), new WeakReference(target, trackResurrection: true));
}

// The bytes the waiting thread allocates the first time it waits on a fresh monitor (or, with null, a fresh Lock).
static long FirstContendedWaitBytes(object? monitor)
{
    Lock gate = new();
    long waited = -1;
    using ManualResetEventSlim held = new();
    Thread holder = new(() =>
    {
        if (monitor is null)
        {
            gate.Enter();
        }
        else
        {
            Monitor.Enter(monitor);
        }

        held.Set();
        Thread.Sleep(200);
        if (monitor is null)
        {
            gate.Exit();
        }
        else
        {
            Monitor.Exit(monitor);
        }
    });
    holder.Start();
    held.Wait();
    Thread waiter = new(() =>
    {
        long before = GC.GetAllocatedBytesForCurrentThread();
        if (monitor is null)
        {
            gate.Enter();
            gate.Exit();
        }
        else
        {
            Monitor.Enter(monitor);
            Monitor.Exit(monitor);
        }

        waited = GC.GetAllocatedBytesForCurrentThread() - before;
    });
    waiter.Start();
    waiter.Join();
    holder.Join();
    return waited;
}

static long SecondMonitorWaitBytes()
{
    object monitor = new();
    _ = FirstContendedWaitBytes(monitor);
    return FirstContendedWaitBytes(monitor);
}

internal sealed class SourceCountingListener : EventListener
{
    public int SourceCount { get; private set; }

    protected override void OnEventSourceCreated(EventSource eventSource)
    {
        SourceCount++;
        base.OnEventSourceCreated(eventSource);
    }
}

// Holds the finaliser thread until released (CheckFinaliserAssumptions).
internal sealed class FinaliserBlocker(ManualResetEventSlim entered, ManualResetEventSlim release)
{
    ~FinaliserBlocker()
    {
        entered.Set();
        release.Wait(TimeSpan.FromSeconds(30));
    }
}

internal sealed class FinalisableTarget
{
    public static volatile bool Finalised;

    ~FinalisableTarget() => Finalised = true;
}
