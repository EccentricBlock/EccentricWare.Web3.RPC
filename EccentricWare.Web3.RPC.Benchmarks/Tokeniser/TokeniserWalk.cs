using System.Text.Json;
using System.Text.Unicode;
using EccentricWare.Web3.RPC.Parsing;

namespace EccentricWare.Web3.RPC.Benchmarks.Tokeniser;

/// <summary>
/// The token surface the walk needs. An adapter over each tokeniser implements it, so one walk drives either and the JIT
/// specialises it per adapter. Kinds use the library's <see cref="JsonTokenKind"/>; the reader adapter maps through a
/// small table (about one load per token, charged to the reader side).
/// </summary>
internal interface IWalkTokens
{
    JsonTokenKind TokenType { get; }

    int TokenStart { get; }

    ReadOnlySpan<byte> ValueSpan { get; }

    bool ValueIsEscaped { get; }

    int CurrentDepth { get; }

    int BytesConsumed { get; }

    /// <summary>Offset to report when <see cref="Read"/> returns false before the root closes.</summary>
    int ErrorOffset { get; }

    bool Read();
}

/// <summary>Adapts <see cref="Utf8JsonReader"/> to <see cref="IWalkTokens"/>. Malformed JSON throws <see cref="JsonException"/>.</summary>
internal ref struct ReaderTokens : IWalkTokens
{
    private static readonly JsonTokenKind[] KindByReaderType =
    [
        JsonTokenKind.None, JsonTokenKind.StartObject, JsonTokenKind.EndObject, JsonTokenKind.StartArray,
        JsonTokenKind.EndArray, JsonTokenKind.PropertyName, JsonTokenKind.None, JsonTokenKind.String,
        JsonTokenKind.Number, JsonTokenKind.True, JsonTokenKind.False, JsonTokenKind.Null,
    ];

    private Utf8JsonReader _reader;

    public ReaderTokens(ReadOnlySpan<byte> json, JsonReaderOptions options)
    {
        _reader = new Utf8JsonReader(json, options);
    }

    public readonly JsonTokenKind TokenType => KindByReaderType[(int)_reader.TokenType];

    public readonly int TokenStart => (int)_reader.TokenStartIndex;

    public readonly ReadOnlySpan<byte> ValueSpan => _reader.ValueSpan;

    public readonly bool ValueIsEscaped => _reader.ValueIsEscaped;

    public readonly int CurrentDepth => _reader.CurrentDepth;

    public readonly int BytesConsumed => (int)_reader.BytesConsumed;

    public readonly int ErrorOffset => (int)_reader.BytesConsumed;

    public bool Read() => _reader.Read();
}

/// <summary>Adapts the production <see cref="JsonTokenizer"/> to <see cref="IWalkTokens"/>. It never throws.</summary>
internal ref struct TokenizerTokens : IWalkTokens
{
    private JsonTokenizer _tokenizer;

    public TokenizerTokens(ReadOnlySpan<byte> json, int maxDepth)
    {
        _tokenizer = new JsonTokenizer(json, maxDepth);
    }

    public readonly JsonTokenKind TokenType => _tokenizer.TokenKind;

    public readonly int TokenStart => _tokenizer.TokenStart;

    public readonly ReadOnlySpan<byte> ValueSpan => _tokenizer.ValueSpan;

    public readonly bool ValueIsEscaped => _tokenizer.ValueIsEscaped;

    public readonly int CurrentDepth => _tokenizer.CurrentDepth;

    public readonly int BytesConsumed => _tokenizer.BytesConsumed;

    public readonly int ErrorOffset => _tokenizer.ErrorOffset;

    public bool Read() => _tokenizer.Read();
}

/// <summary>Outcome of a walk. Values are ordered so that a lower value wins when the walk keeps going.</summary>
public enum WalkStatus : byte
{
    Ok,
    InvalidUtf8,
    InvalidJson,
    DepthExceeded,
    TrailingContent,
    InvalidRoot,
    BatchTooLarge,
    DuplicateMember,
    InvalidEnvelope,
    InvalidItem,
}

public readonly record struct WalkResult(WalkStatus Status, int Offset, int Messages);

/// <summary>
/// Walk-shaped driver ported from the R1 spike and used identically by both tokenisers: it matches envelope keys by length and bytes, keeps a
/// presence mask per message, checks depth on every Start token, walks every value with <c>Read()</c> (never
/// <c>Skip</c>, F31), stops when the root closes and scans trailing bytes itself (F3). Syntax and depth errors
/// stop the walk; envelope defects are recorded and the walk continues so a later syntax error still wins.
/// It does not detect duplicate keys below the envelope or unescape keys; both cost the same under either tokeniser.
/// </summary>
internal static class TokeniserWalk
{
    /// <summary>Request depth limit (the walk-message criteria: depth 32 passes, 33 gives DepthExceeded).</summary>
    public const int MaxDepth = 32;

    public const int MaxBatchItems = 100;

    private const int JsonRpcBit = 1 << 0;
    private const int IdBit = 1 << 1;
    private const int MethodBit = 1 << 2;
    private const int ParamsBit = 1 << 3;
    private const int ResultBit = 1 << 4;
    private const int ErrorBit = 1 << 5;
    private const int RequiredRequestBits = JsonRpcBit | MethodBit;

    /// <summary>Option A: <c>Utf8.IsValid</c>, then the walk over <see cref="Utf8JsonReader"/> inside one try/catch.</summary>
    public static WalkResult WithReader(ReadOnlySpan<byte> json)
    {
        if (!Utf8.IsValid(json))
        {
            return new WalkResult(WalkStatus.InvalidUtf8, 0, 0);
        }

        // The reader's own limit is the walk limit + 1, as a backstop (§6.1).
        var tokens = new ReaderTokens(json, new JsonReaderOptions { MaxDepth = MaxDepth + 1 });
        try
        {
            return Run(ref tokens, json);
        }
        catch (JsonException)
        {
            return new WalkResult(WalkStatus.InvalidJson, tokens.BytesConsumed, 0);
        }
    }

    /// <summary>Option B: <c>Utf8.IsValid</c>, then the same walk over the production <see cref="JsonTokenizer"/>, with no catch.</summary>
    public static WalkResult WithTokenizer(ReadOnlySpan<byte> json)
    {
        if (!Utf8.IsValid(json))
        {
            return new WalkResult(WalkStatus.InvalidUtf8, 0, 0);
        }

        // The same backstop limit as the reader's; the walk's own check fires first.
        var tokens = new TokenizerTokens(json, MaxDepth + 1);
        return Run(ref tokens, json);
    }

    public static WalkResult Run<T>(ref T tokens, ReadOnlySpan<byte> json)
        where T : IWalkTokens, allows ref struct
    {
        if (!tokens.Read())
        {
            return new WalkResult(WalkStatus.InvalidJson, tokens.ErrorOffset, 0);
        }

        var outcome = new Outcome();
        bool completed = tokens.TokenType switch
        {
            JsonTokenKind.StartObject => WalkMessage(ref tokens, ref outcome),
            JsonTokenKind.StartArray => WalkBatch(ref tokens, ref outcome),
            _ => outcome.Stop(WalkStatus.InvalidRoot, tokens.TokenStart),
        };

        if (!completed)
        {
            return new WalkResult(outcome.Status, outcome.Offset, outcome.Messages);
        }

        int end = tokens.BytesConsumed;
        int trailing = json.Slice(end).IndexOfAnyExcept(" \t\r\n"u8);
        if (trailing >= 0)
        {
            return new WalkResult(WalkStatus.TrailingContent, end + trailing, outcome.Messages);
        }

        return new WalkResult(outcome.Status, outcome.Offset, outcome.Messages);
    }

    // The tokeniser sits on the message's StartObject. Returns false if the walk must stop.
    private static bool WalkMessage<T>(ref T tokens, ref Outcome outcome)
        where T : IWalkTokens, allows ref struct
    {
        if (!CheckDepth(ref tokens, ref outcome))
        {
            return false;
        }

        int seen = 0;
        while (true)
        {
            if (!tokens.Read())
            {
                return outcome.Stop(WalkStatus.InvalidJson, tokens.ErrorOffset);
            }

            if (tokens.TokenType == JsonTokenKind.EndObject)
            {
                break;
            }

            // PropertyName. The real walk unescapes an escaped key and matches it.
            // shortcut: an escaped key counts as unknown here, unescape it if a benchmark payload escapes an envelope key.
            int bit = tokens.ValueIsEscaped ? 0 : MatchEnvelopeKey(tokens.ValueSpan);
            if ((seen & bit) != 0)
            {
                outcome.Record(WalkStatus.DuplicateMember, tokens.TokenStart);
            }

            seen |= bit;

            if (!tokens.Read())
            {
                return outcome.Stop(WalkStatus.InvalidJson, tokens.ErrorOffset);
            }

            JsonTokenKind value = tokens.TokenType;
            if (value is JsonTokenKind.StartObject or JsonTokenKind.StartArray)
            {
                if (bit is JsonRpcBit or MethodBit or IdBit)
                {
                    outcome.Record(WalkStatus.InvalidEnvelope, tokens.TokenStart);
                }

                if (!WalkContainer(ref tokens, ref outcome))
                {
                    return false;
                }
            }
            else if (bit == JsonRpcBit)
            {
                if (value != JsonTokenKind.String || tokens.ValueIsEscaped || !tokens.ValueSpan.SequenceEqual("2.0"u8))
                {
                    outcome.Record(WalkStatus.InvalidEnvelope, tokens.TokenStart);
                }
            }
            else if (bit == MethodBit)
            {
                if (value != JsonTokenKind.String || tokens.ValueSpan.IsEmpty)
                {
                    outcome.Record(WalkStatus.InvalidEnvelope, tokens.TokenStart);
                }
            }
            else if (bit == IdBit && value is not (JsonTokenKind.String or JsonTokenKind.Number or JsonTokenKind.Null))
            {
                outcome.Record(WalkStatus.InvalidEnvelope, tokens.TokenStart);
            }
        }

        if ((seen & RequiredRequestBits) != RequiredRequestBits || (seen & (ResultBit | ErrorBit)) != 0)
        {
            outcome.Record(WalkStatus.InvalidEnvelope, tokens.TokenStart);
        }

        outcome.Messages++;
        return true;
    }

    // The tokeniser sits on the batch's StartArray.
    private static bool WalkBatch<T>(ref T tokens, ref Outcome outcome)
        where T : IWalkTokens, allows ref struct
    {
        if (!CheckDepth(ref tokens, ref outcome))
        {
            return false;
        }

        int items = 0;
        while (true)
        {
            if (!tokens.Read())
            {
                return outcome.Stop(WalkStatus.InvalidJson, tokens.ErrorOffset);
            }

            JsonTokenKind token = tokens.TokenType;
            if (token == JsonTokenKind.EndArray)
            {
                break;
            }

            if (++items > MaxBatchItems)
            {
                // The walk stops at item MaxBatchItems + 1 and ignores what follows.
                return outcome.Stop(WalkStatus.BatchTooLarge, tokens.TokenStart);
            }

            if (token == JsonTokenKind.StartObject)
            {
                if (!WalkMessage(ref tokens, ref outcome))
                {
                    return false;
                }
            }
            else
            {
                outcome.Record(WalkStatus.InvalidItem, tokens.TokenStart);
                if (token == JsonTokenKind.StartArray && !WalkContainer(ref tokens, ref outcome))
                {
                    return false;
                }
            }
        }

        if (items == 0)
        {
            outcome.Record(WalkStatus.InvalidEnvelope, tokens.TokenStart);
        }

        return true;
    }

    // Walks a nested container token by token. The tokeniser sits on its Start token.
    private static bool WalkContainer<T>(ref T tokens, ref Outcome outcome)
        where T : IWalkTokens, allows ref struct
    {
        if (!CheckDepth(ref tokens, ref outcome))
        {
            return false;
        }

        int depth = tokens.CurrentDepth;
        while (true)
        {
            if (!tokens.Read())
            {
                return outcome.Stop(WalkStatus.InvalidJson, tokens.ErrorOffset);
            }

            switch (tokens.TokenType)
            {
                case JsonTokenKind.StartObject or JsonTokenKind.StartArray:
                    if (!CheckDepth(ref tokens, ref outcome))
                    {
                        return false;
                    }

                    break;
                case JsonTokenKind.EndObject or JsonTokenKind.EndArray:
                    if (tokens.CurrentDepth == depth)
                    {
                        return true;
                    }

                    break;
                default:
                    break;
            }
        }
    }

    // The root container has CurrentDepth 0, so a Start token opens container number CurrentDepth + 1.
    private static bool CheckDepth<T>(ref T tokens, ref Outcome outcome)
        where T : IWalkTokens, allows ref struct
        => tokens.CurrentDepth + 1 <= MaxDepth || outcome.Stop(WalkStatus.DepthExceeded, tokens.TokenStart);

    // Length first, then bytes. Returns 0 for a key outside the envelope.
    private static int MatchEnvelopeKey(ReadOnlySpan<byte> key) => key.Length switch
    {
        2 when key.SequenceEqual("id"u8) => IdBit,
        5 when key.SequenceEqual("error"u8) => ErrorBit,
        6 when key.SequenceEqual("method"u8) => MethodBit,
        6 when key.SequenceEqual("params"u8) => ParamsBit,
        6 when key.SequenceEqual("result"u8) => ResultBit,
        7 when key.SequenceEqual("jsonrpc"u8) => JsonRpcBit,
        _ => 0,
    };

    private struct Outcome
    {
        public WalkStatus Status;
        public int Offset;
        public int Messages;

        // Keeps the lowest non-Ok status, so the walk can continue past envelope defects.
        public void Record(WalkStatus status, int offset)
        {
            if (Status == WalkStatus.Ok || status < Status)
            {
                Status = status;
                Offset = offset;
            }
        }

        public bool Stop(WalkStatus status, int offset)
        {
            Status = status;
            Offset = offset;
            return false;
        }
    }
}
