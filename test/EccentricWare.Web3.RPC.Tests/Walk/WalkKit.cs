using System.Text;
using EccentricWare.Web3.RPC.Buffers;
using EccentricWare.Web3.RPC.Methods;
using EccentricWare.Web3.RPC.Parsing;
using EccentricWare.Web3.RPC.Tests.Envelope;

namespace EccentricWare.Web3.RPC.Tests.Walk;

/// <summary>
/// Runs <see cref="RpcRequestWalk"/> the way the parser will: rent a state, attach the payload, walk, create the handle.
/// JSON escapes in test strings are written <c>\\u</c>, so the payload holds a backslash.
/// </summary>
internal static class WalkKit
{
    public static readonly RpcMethodRegistry Registry = new RpcMethodRegistryBuilder().Build();

    public static readonly RpcParserOptions Strict = RpcParserOptions.Default;

    public static readonly RpcParserOptions Compatible = RpcParserOptions.Default with { Profile = RpcProfile.Compatible };

    public static readonly RpcParserOptions Permissive = RpcParserOptions.Default with { Profile = RpcProfile.Permissive };

    /// <summary>
    /// Strict with object <c>params</c> allowed (§6.5 object-params row), for tests about nested objects that sit straight under
    /// <c>params</c>; the walk's context is EVM, whose Strict profile rejects object params.
    /// </summary>
    public static readonly RpcParserOptions StrictObjectParams = RpcParserOptions.Default with { Profile = RpcProfile.Strict with { AllowObjectParams = true } };

    public static RpcParserOptions Profile(string name) => name switch
    {
        "Strict" => Strict,
        "Compatible" => Compatible,
        "Permissive" => Permissive,
        _ => throw new ArgumentException(name, nameof(name)),
    };

    public static RpcParserOptions With(RpcParserOptions options, Func<RpcParserLimits, RpcParserLimits> limits) =>
        options with { Limits = limits(options.Limits) };

    public static byte[] Utf8(string json) => Encoding.UTF8.GetBytes(json);

    public static WalkResult Walk(string json, RpcParserOptions? options = null, RpcBufferPool? pool = null, bool borrowed = false) =>
        Walk(Utf8(json), options, pool, borrowed);

    public static WalkResult Walk(byte[] payload, RpcParserOptions? options = null, RpcBufferPool? pool = null, bool borrowed = false)
    {
        options ??= Strict;
        pool ??= EnvelopeTestKit.NewPool();
        EnvelopeState state = Attach(pool, payload, options, borrowed);
        RpcParseError error = RpcRequestWalk.Walk(state, options, Registry);
        return new WalkResult(state, state.CreateEnvelope(), error, payload);
    }

    public static EnvelopeState Attach(RpcBufferPool pool, byte[] payload, RpcParserOptions options, bool borrowed)
    {
        EnvelopeState state = EnvelopeState.Rent(pool, RpcDirection.ClientToServer, EnvelopeTestKit.Context, options.Limits.MaxArenaBytes);
        if (borrowed)
        {
            state.AttachBorrowedPayload(payload, 0, payload.Length);
            return state;
        }

        if (!pool.TryRent(Math.Max(1, payload.Length), out byte[]? array))
        {
            throw new InvalidOperationException("The payload rent was refused.");
        }

        payload.CopyTo(array, 0);
        state.AttachRentedPayload(array, payload.Length);
        return state;
    }

    /// <summary>The absolute offset of the <paramref name="occurrence"/>-th (0-based) <paramref name="text"/> in <paramref name="payload"/>.</summary>
    public static int OffsetOf(byte[] payload, string text, int occurrence = 0)
    {
        byte[] needle = Utf8(text);
        int from = 0;
        for (int i = 0; ; i++)
        {
            int index = payload.AsSpan(from).IndexOf(needle);
            if (index < 0)
            {
                throw new ArgumentException($"'{text}' occurrence {occurrence} is not in the payload.", nameof(text));
            }

            if (i == occurrence)
            {
                return from + index;
            }

            from += index + 1;
        }
    }

    public static string Nest(int depth, string inner = "1") =>
        string.Concat(Enumerable.Repeat("[", depth)) + inner + string.Concat(Enumerable.Repeat("]", depth));
}

/// <summary>A walked envelope with its inputs. Dispose returns the state.</summary>
internal sealed class WalkResult(EnvelopeState state, RpcEnvelope envelope, RpcParseError error, byte[] payload) : IDisposable
{
    public EnvelopeState State { get; } = state;

    public RpcEnvelope Envelope { get; } = envelope;

    public RpcParseError Error { get; } = error;

    public byte[] Payload { get; } = payload;

    public RpcMessage Message
    {
        get
        {
            Assert.AreEqual(RpcParseStatus.Success, Envelope.Status, "The envelope failed, so it has no message.");
            Assert.AreEqual(1, Envelope.Count);
            return Envelope[0];
        }
    }

    public RpcMessageStatus Status => Message.Status;

    public RpcMessageFlags Flags => Message.Flags;

    public int ErrorOffset => Envelope.GetMessageError(0).Offset;

    public string Method => Encoding.UTF8.GetString(Envelope.GetMethodName(0));

    public string Id => Encoding.UTF8.GetString(Envelope.GetIdToken(0));

    public string Text(JsonRange range) => Encoding.UTF8.GetString(Envelope.Slice(range));

    public int OffsetOf(string text, int occurrence = 0) => WalkKit.OffsetOf(Payload, text, occurrence);

    public void AssertPayloadFailure(RpcParseStatus status, int offset)
    {
        Assert.AreEqual(status, Error.Status);
        Assert.AreEqual(status, Envelope.Status);
        Assert.AreEqual(offset, Error.Offset, "payload-level offset");
        Assert.AreEqual(-1, Error.MessageIndex);
        Assert.AreEqual(0, Envelope.Count, "A payload-level failure exposes no message, so no id (§7.1).");
    }

    public void AssertMessage(RpcMessageStatus status, int offset)
    {
        Assert.AreEqual(RpcParseStatus.Success, Error.Status, "A single message never fails the envelope (§6.8).");
        Assert.AreEqual(status, Status);
        Assert.AreEqual(offset, ErrorOffset, "message error offset");
    }

    public void AssertMessage(RpcMessageStatus status, string offsetOf, int occurrence = 0) =>
        AssertMessage(status, OffsetOf(offsetOf, occurrence));

    public void AssertSuccess(RpcMessageFlags flags = RpcMessageFlags.None)
    {
        Assert.AreEqual(RpcParseStatus.Success, Error.Status);
        Assert.AreEqual(RpcMessageStatus.Success, Status, $"error at {ErrorOffset}");
        Assert.AreEqual(-1, ErrorOffset);
        Assert.AreEqual(flags, Flags & flags, $"flags {Flags}");
    }

    public void Dispose() => Envelope.Dispose();
}
