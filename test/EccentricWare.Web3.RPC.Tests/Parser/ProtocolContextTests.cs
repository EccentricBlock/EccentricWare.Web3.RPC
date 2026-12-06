using System.Buffers;
using EccentricWare.Web3.RPC.Buffers;
using EccentricWare.Web3.RPC.Parsing;
using EccentricWare.Web3.RPC.Tests.Envelope;
using EccentricWare.Web3.RPC.Tests.Ingest;

namespace EccentricWare.Web3.RPC.Tests.Parser;

/// <summary>
/// §7.1 and §20 DR10: a context with protocol <c>Unknown</c> or an undefined value is a caller error. Every entry point
/// throws <see cref="ArgumentOutOfRangeException"/> synchronously, before it rents, reads or emits anything.
/// </summary>
[TestClass]
public sealed class ProtocolContextTests
{
    public static IEnumerable<object[]> Cases =>
        from entry in new[] { Entry.Span, Entry.Sequence, Entry.Borrowed, Entry.Stream }
        from protocol in new[] { RpcProtocol.Unknown, (RpcProtocol)3, (RpcProtocol)255 }
        select new object[] { entry, protocol };

    [TestMethod]
    [DynamicData(nameof(Cases))]
    public void MissingProtocol_ThrowsBeforeAnyRentReadOrEvent(Entry entry, RpcProtocol protocol)
    {
        var sink = new ParseEventSink();
        RpcBufferPool pool = EnvelopeTestKit.NewPool();
        RpcParser parser = ParserKit.Parser(pool: pool, events: ParseEventSink.Hub(sink));
        byte[] payload = ParserKit.Utf8("""[{"jsonrpc":"2.0","id":1,"method":"eth_chainId"}]""");
        RpcParseContext context = ParserKit.Context with { Protocol = protocol, ExchangeId = 0 };
        var stream = new ScriptedStream(payload);
        long outstanding = pool.OutstandingBytes;
        int pooledStates = pool.EnvelopeStates.Count;

        ArgumentOutOfRangeException thrown = Assert.ThrowsExactly<ArgumentOutOfRangeException>(() =>
        {
            switch (entry)
            {
                case Entry.Span:
                    parser.TryParseRequest(payload, in context, out _, out _);
                    break;
                case Entry.Sequence:
                    parser.TryParseRequest(new ReadOnlySequence<byte>(payload), in context, out _, out _);
                    break;
                case Entry.Borrowed:
                    parser.TryParseRequestBorrowed(payload, in context, out _, out _);
                    break;
                default:
                    // Synchronous: the call throws; no faulted task is returned.
#pragma warning disable CA2012 // The call throws before a ValueTask exists.
                    _ = parser.ParseRequestAsync(stream, null, context, CancellationToken.None);
#pragma warning restore CA2012
                    break;
            }
        });

        Assert.AreEqual("context", thrown.ParamName);
        Assert.AreEqual(outstanding, pool.OutstandingBytes, "nothing rented");
        Assert.AreEqual(pooledStates, pool.EnvelopeStates.Count, "no envelope state taken");
        Assert.AreEqual(0, stream.Reads, "the body was not read");
        Assert.IsEmpty(sink.Events, "no event emitted");
    }

    [TestMethod]
    public void DefinedProtocols_AreAccepted()
    {
        foreach (RpcProtocol protocol in new[] { RpcProtocol.Evm, RpcProtocol.Solana })
        {
            using Parsed p = ParserKit.Parse(ParserKit.Parser(), ParserKit.Utf8("""{"jsonrpc":"2.0","id":1,"method":"a"}"""), Entry.Span, ParserKit.Context with { Protocol = protocol });
            Assert.AreEqual(RpcParseStatus.Success, p.Status);
            Assert.AreEqual(protocol, p.Envelope.Protocol);
        }
    }
}
