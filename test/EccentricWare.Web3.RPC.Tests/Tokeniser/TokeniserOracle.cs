using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.Unicode;
using EccentricWare.Web3.RPC.Parsing;

namespace EccentricWare.Web3.RPC.Tests.Tokeniser;

/// <summary>
/// The differential oracle: <see cref="Utf8JsonReader"/> (default options apart from <c>MaxDepth</c>, <c>isFinalBlock: true</c>)
/// against <see cref="JsonTokenizer"/>, at document level and token by token. Ported from the R1 spike's
/// <c>R1CorrectnessCheck</c> and made stricter: when the tokeniser fails, the reader must throw on the same read.
/// </summary>
internal static class TokeniserOracle
{
    /// <summary>The reader's default depth limit, used when no other limit is given.</summary>
    public const int DefaultMaxDepth = 64;

    private static readonly JsonTokenKind[] KindByReaderType = BuildKindMap();

    /// <summary>Document acceptance through the reader: <c>Utf8.IsValid</c>, then the reader must read to the end.</summary>
    public static bool ReaderAccepts(ReadOnlySpan<byte> json, int maxDepth = DefaultMaxDepth)
    {
        if (!Utf8.IsValid(json))
        {
            return false;
        }

        try
        {
            var reader = new Utf8JsonReader(json, new JsonReaderOptions { MaxDepth = maxDepth });
            while (reader.Read())
            {
            }

            return true;
        }
        catch (JsonException)
        {
            return false;
        }
    }

    /// <summary>The same definition through the tokeniser: <c>Utf8.IsValid</c>, the root closes, and only whitespace follows.</summary>
    public static bool TokenizerAccepts(ReadOnlySpan<byte> json, int maxDepth = DefaultMaxDepth)
    {
        if (!Utf8.IsValid(json))
        {
            return false;
        }

        Span<ulong> scratch = stackalloc ulong[JsonTokenizer.DepthScratchLength(JsonTokenizer.MaxDepthCeiling)];
        FillHostile(scratch, json);
        var tokenizer = new JsonTokenizer(json, maxDepth, scratch);
        while (tokenizer.Read())
        {
        }

        return tokenizer.IsComplete && json.Slice(tokenizer.BytesConsumed).IndexOfAnyExcept(JsonTokenizer.Whitespace) < 0;
    }

    /// <summary>
    /// Steps both in lockstep over valid UTF-8 and compares every token up to the root's end or the first error:
    /// kind, start, value bytes, escaped flag, depth and bytes consumed. The tokeniser may stop only where the reader
    /// throws (on an error) or yields nothing more (after the root). Returns <see langword="null"/> on agreement.
    /// Inputs that fail <c>Utf8.IsValid</c> are not compared and return <see langword="null"/>.
    /// </summary>
    public static string? CompareTokens(ReadOnlySpan<byte> json, ref long tokensCompared, int maxDepth = DefaultMaxDepth)
    {
        if (!Utf8.IsValid(json))
        {
            return null;
        }

        Span<ulong> scratch = stackalloc ulong[JsonTokenizer.DepthScratchLength(JsonTokenizer.MaxDepthCeiling)];
        FillHostile(scratch, json);
        var tokenizer = new JsonTokenizer(json, maxDepth, scratch);
        var reader = new Utf8JsonReader(json, new JsonReaderOptions { MaxDepth = maxDepth });
        for (int index = 0; ; index++)
        {
            bool readerHasToken;
            bool readerThrew = false;
            try
            {
                readerHasToken = reader.Read();
            }
            catch (JsonException)
            {
                readerHasToken = false;
                readerThrew = true;
            }

            bool tokenizerHasToken = tokenizer.Read();
            if (!tokenizerHasToken)
            {
                if (tokenizer.HasError && !readerThrew)
                {
                    return Describe(index, $"tokeniser stopped ({tokenizer.Error} at {tokenizer.ErrorOffset}), reader {(readerHasToken ? "read " + reader.TokenType : "ended")}");
                }

                if (tokenizer.IsComplete && readerHasToken)
                {
                    return Describe(index, $"tokeniser closed the root, reader read {reader.TokenType}");
                }

                return null;
            }

            if (!readerHasToken)
            {
                return Describe(index, $"reader {(readerThrew ? "threw" : "ended")}, tokeniser read {tokenizer.TokenKind} at {tokenizer.TokenStart}");
            }

            tokensCompared++;
            if (KindByReaderType[(int)reader.TokenType] != tokenizer.TokenKind
                || reader.TokenStartIndex != tokenizer.TokenStart
                || !reader.ValueSpan.SequenceEqual(tokenizer.ValueSpan)
                || reader.ValueIsEscaped != tokenizer.ValueIsEscaped
                || reader.CurrentDepth != tokenizer.CurrentDepth
                || reader.BytesConsumed != tokenizer.BytesConsumed)
            {
                return Describe(
                    index,
                    $"reader {reader.TokenType} at {reader.TokenStartIndex} depth {reader.CurrentDepth} consumed {reader.BytesConsumed} escaped {reader.ValueIsEscaped}, "
                    + $"tokeniser {tokenizer.TokenKind} at {tokenizer.TokenStart} depth {tokenizer.CurrentDepth} consumed {tokenizer.BytesConsumed} escaped {tokenizer.ValueIsEscaped}");
            }
        }
    }

    /// <summary>
    /// Document-level and token-level comparison with the reader, then the oracle-free error checks of
    /// <see cref="CheckError"/>. Returns <see langword="null"/> on agreement.
    /// </summary>
    public static string? Compare(ReadOnlySpan<byte> json, ref long tokensCompared, int maxDepth = DefaultMaxDepth)
    {
        bool reader = ReaderAccepts(json, maxDepth);
        bool tokenizer = TokenizerAccepts(json, maxDepth);
        if (reader != tokenizer)
        {
            return $"document: reader {(reader ? "accepts" : "rejects")}, tokeniser {(tokenizer ? "accepts" : "rejects")}";
        }

        return CompareTokens(json, ref tokensCompared, maxDepth) ?? CheckError(json, maxDepth);
    }

    /// <summary>
    /// Checks the error class and offset without the reader, which reports neither exactly. For an error at offset E:
    /// <list type="bullet">
    /// <item><see cref="JsonTokenizerError.UnexpectedEnd"/> has E equal to the input length;</item>
    /// <item>otherwise the bytes before E read without error (they complete or run out), and the bytes through E alone
    /// give the same error at E, so E is the first offending byte;</item>
    /// <item><see cref="JsonTokenizerError.DepthExceeded"/> sits on a <c>[</c> or <c>{</c> and disappears at E when the
    /// limit is one higher; any other error stays the same at the ceiling.</item>
    /// </list>
    /// Returns <see langword="null"/> when the input completes or every check holds.
    /// </summary>
    public static string? CheckError(ReadOnlySpan<byte> json, int maxDepth = DefaultMaxDepth)
    {
        (JsonTokenizerError error, int offset) = Outcome(json, maxDepth);
        if (error == JsonTokenizerError.None)
        {
            return null;
        }

        if (offset < 0 || offset > json.Length || (error == JsonTokenizerError.UnexpectedEnd) != (offset == json.Length))
        {
            return $"error check: {error} at {offset} in {json.Length} bytes";
        }

        if (error == JsonTokenizerError.UnexpectedEnd)
        {
            return null;
        }

        (JsonTokenizerError before, int beforeOffset) = Outcome(json.Slice(0, offset), maxDepth);
        if (before is not (JsonTokenizerError.None or JsonTokenizerError.UnexpectedEnd))
        {
            return $"error check: {error} at {offset}, but the bytes before it fail with {before} at {beforeOffset}";
        }

        (JsonTokenizerError through, int throughOffset) = Outcome(json.Slice(0, offset + 1), maxDepth);
        if (through != error || throughOffset != offset)
        {
            return $"error check: {error} at {offset}, but the bytes through it give {through} at {throughOffset}";
        }

        if (error == JsonTokenizerError.DepthExceeded)
        {
            (JsonTokenizerError raised, int raisedOffset) = Outcome(json, maxDepth + 1);
            if (json[offset] is not ((byte)'[' or (byte)'{')
                || (maxDepth < JsonTokenizer.MaxDepthCeiling && raised == error && raisedOffset == offset))
            {
                return $"error check: DepthExceeded at {offset} does not depend on the limit";
            }
        }
        else
        {
            (JsonTokenizerError deep, int deepOffset) = Outcome(json, JsonTokenizer.MaxDepthCeiling);
            if (deep != error || deepOffset != offset)
            {
                return $"error check: {error} at {offset} becomes {deep} at {deepOffset} at the depth ceiling";
            }
        }

        return null;
    }

    private static (JsonTokenizerError Error, int Offset) Outcome(ReadOnlySpan<byte> json, int maxDepth)
    {
        Span<ulong> scratch = stackalloc ulong[JsonTokenizer.DepthScratchLength(JsonTokenizer.MaxDepthCeiling)];
        FillHostile(scratch, json);
        var tokenizer = new JsonTokenizer(json, maxDepth, scratch);
        while (tokenizer.Read())
        {
        }

        return (tokenizer.Error, tokenizer.ErrorOffset);
    }

    /// <summary>A short printable form of a payload for failure messages.</summary>
    public static string Show(ReadOnlySpan<byte> json)
    {
        const int Limit = 160;
        var builder = new StringBuilder();
        foreach (byte b in json.Slice(0, Math.Min(json.Length, Limit)))
        {
            builder.Append(b is >= 0x20 and < 0x7F ? ((char)b).ToString() : string.Create(CultureInfo.InvariantCulture, $"<{b:X2}>"));
        }

        return json.Length > Limit ? builder.Append("...").ToString() : builder.ToString();
    }

    /// <summary>
    /// Fills the depth scratch with seeded garbage before a run, so every differential exercises unzeroed scratch. The
    /// pattern derives from the input (xorshift64 seeded by its length and first bytes), so a failure reproduces from the
    /// input alone, whatever order the tests run in.
    /// </summary>
    public static void FillHostile(Span<ulong> scratch, ReadOnlySpan<byte> json)
    {
        ulong state = 0x9E3779B97F4A7C15UL ^ ((ulong)json.Length * 0xBF58476D1CE4E5B9UL) ^ TokeniserMutator.Seed;
        for (int i = 0; i < Math.Min(json.Length, 8); i++)
        {
            state = (state << 8) ^ json[i] ^ (state >> 56);
        }

        state |= 1;
        for (int i = 0; i < scratch.Length; i++)
        {
            state ^= state << 13;
            state ^= state >> 7;
            state ^= state << 17;
            scratch[i] = state;
        }
    }

    private static string Describe(int index, string detail) => string.Create(CultureInfo.InvariantCulture, $"token {index}: {detail}");

    private static JsonTokenKind[] BuildKindMap()
    {
        var map = new JsonTokenKind[16];
        map[(int)JsonTokenType.StartObject] = JsonTokenKind.StartObject;
        map[(int)JsonTokenType.EndObject] = JsonTokenKind.EndObject;
        map[(int)JsonTokenType.StartArray] = JsonTokenKind.StartArray;
        map[(int)JsonTokenType.EndArray] = JsonTokenKind.EndArray;
        map[(int)JsonTokenType.PropertyName] = JsonTokenKind.PropertyName;
        map[(int)JsonTokenType.String] = JsonTokenKind.String;
        map[(int)JsonTokenType.Number] = JsonTokenKind.Number;
        map[(int)JsonTokenType.True] = JsonTokenKind.True;
        map[(int)JsonTokenType.False] = JsonTokenKind.False;
        map[(int)JsonTokenType.Null] = JsonTokenKind.Null;
        return map;
    }
}

/// <summary>
/// Seeded mutation of valid seeds into valid-UTF-8 inputs, extended from the R1 spike's generator: byte replace,
/// delete, insert, truncate, duplicate a run, swap, plus inserting grammar fragments (escapes, number parts, literals,
/// brackets, multi-byte characters). A mutation that breaks UTF-8 is redrawn, so every input is valid UTF-8.
/// The deep seed set nests across the inline stack word (depth 64) and the first scratch word (128), so the fuzzing
/// also covers the caller-scratch part of the depth stack.
/// </summary>
internal sealed class TokeniserMutator
{
    /// <summary>The seed shared by every differential run, so a reported index reproduces.</summary>
    public const int Seed = 20261125;

    private static readonly byte[] Alphabet = "{}[]:,\"\\/ \t\r\n0123456789-+.eEtrufalsnxu*"u8.ToArray();

    private static readonly byte[][] Fragments =
    [
        .. new[]
        {
            "\\u00e9", "\\uD83D\\uDE00", "\\uDC00", "\\u12", "\\x", "\\", "\"", "\"\"", "1e5", "-0", "0.5", "1.", "01", ".5",
            "e+", "true", "false", "null", "nul", "{}", "[]", "[", "]", "{", "}", ",", ":", ",]", ",}", "/*", "//",
            "\"a\":", "\"\\\"\"", "[[[[", "]]]]", "é", "€", "😀",
        }.Select(static s => Encoding.UTF8.GetBytes(s)),
        [0x00], [0x1F], [0x7F], [0x0C], [0x0B],
    ];

    // Either side of the inline word (64) and the first scratch word (128).
    private static readonly int[] DeepAlternatingDepths = [62, 63, 64, 65, 66, 126, 127, 128, 129, 130, 200];

    private readonly byte[][] _seeds;
    private readonly Random _random;

    public TokeniserMutator(int seed = Seed, bool deep = false)
    {
        _random = new Random(seed);
        _seeds = deep ? DeepSeeds() :
        [
            .. TokeniserCorpus.RpcSeeds.Select(static s => Encoding.UTF8.GetBytes(s.Json)),
            .. TokeniserCorpus.Cases.Where(static c => c.Accept && c.Json.Length <= 2048).Select(static c => c.Json),
        ];
    }

    private static byte[][] DeepSeeds()
    {
        byte[] call = Encoding.UTF8.GetBytes(TokeniserCorpus.RpcSeeds[1].Json);
        return
        [
            .. DeepAlternatingDepths.Select(Nested.Alternating),
            Nested.Objects(127),
            Nested.Arrays(129),
            [.. Enumerable.Repeat((byte)'[', 100), .. call, .. Enumerable.Repeat((byte)']', 100)],
            Encoding.UTF8.GetBytes(string.Concat(Enumerable.Repeat("{\"k\\n\":[1,", 70)) + "\"x\"" + string.Concat(Enumerable.Repeat("]}", 70))),
        ];
    }

    /// <summary>Returns the next mutated input. It is always valid UTF-8.</summary>
    public byte[] Next()
    {
        while (true)
        {
            byte[] candidate = Mutate(_seeds[_random.Next(_seeds.Length)]);
            if (Utf8.IsValid(candidate))
            {
                return candidate;
            }
        }
    }

    private byte[] Mutate(byte[] seed)
    {
        List<byte> bytes = [.. seed];
        int edits = 1 + _random.Next(3);
        for (int e = 0; e < edits && bytes.Count > 0; e++)
        {
            int at = _random.Next(bytes.Count);
            byte b = _random.Next(16) == 0 ? (byte)_random.Next(0x20) : Alphabet[_random.Next(Alphabet.Length)];
            switch (_random.Next(7))
            {
                case 0:
                    bytes[at] = b;
                    break;
                case 1:
                    bytes.RemoveAt(at);
                    break;
                case 2:
                    bytes.Insert(at, b);
                    break;
                case 3:
                    bytes.RemoveRange(at, bytes.Count - at);
                    break;
                case 4:
                    int length = Math.Min(1 + _random.Next(16), bytes.Count - at);
                    bytes.InsertRange(at, bytes.GetRange(at, length));
                    break;
                case 5:
                    bytes.InsertRange(at, Fragments[_random.Next(Fragments.Length)]);
                    break;
                default:
                    int other = _random.Next(bytes.Count);
                    (bytes[at], bytes[other]) = (bytes[other], bytes[at]);
                    break;
            }
        }

        return [.. bytes];
    }
}
