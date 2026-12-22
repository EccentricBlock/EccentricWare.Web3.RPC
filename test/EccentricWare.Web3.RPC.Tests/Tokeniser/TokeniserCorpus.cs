using System.Text;

namespace EccentricWare.Web3.RPC.Tests.Tokeniser;

/// <summary>One conformance case and its explicit document-level result.</summary>
/// <param name="Name">Rule group and case, for failure messages.</param>
/// <param name="Json">The payload bytes.</param>
/// <param name="Accept">
/// Whether a document is accepted: <c>Utf8.IsValid</c>, then RFC 8259 with depth at most 64 (the reader's default), then
/// only whitespace after the root.
/// </param>
internal sealed record CorpusCase(string Name, byte[] Json, bool Accept)
{
    public override string ToString() => Name;
}

/// <summary>
/// The hand-written conformance corpus: every RFC 8259 rule the tokeniser enforces, plus JSONTestSuite-style edge cases
/// (structure, root scalars, literals, numbers, strings and escapes, member names, comments, whitespace, invalid UTF-8,
/// depth and size). Each case states its expected result. JSON escapes are written as <c>\\u</c> in C# source.
/// </summary>
internal static class TokeniserCorpus
{
    // Declared before Cases: static initialisers run in source order, and Build reads it.
    /// <summary>JSON-RPC payloads: corpus cases and seeds for the mutation fuzzer.</summary>
    internal static readonly (string Name, string Json)[] RpcSeeds =
    [
        ("eth-block-number", "{\"jsonrpc\":\"2.0\",\"id\":1,\"method\":\"eth_blockNumber\",\"params\":[]}"),
        ("eth-call", "{\"jsonrpc\":\"2.0\",\"id\":\"req-7\",\"method\":\"eth_call\",\"params\":[{\"from\":\"0x8ba1f109551bd432803012645ac136ddd64dba72\",\"to\":\"0xa0b86991c6218b36c1d19d4a2e9eb0ce3606eb48\",\"gas\":\"0x5208\",\"value\":\"0x0\",\"data\":\"0xa9059cbb0000000000000000000000008ba1f109551bd432803012645ac136ddd64dba72\"},\"latest\"]}"),
        ("escaped-method", "{\"jsonrpc\":\"2.0\",\"id\":null,\"method\":\"eth_\\u0063all\",\"params\":[{\"to\":\"0x00\"},{\"blockHash\":\"0x01\",\"requireCanonical\":true}]}"),
        ("numbers-and-literals", "{\"a\":[1,-2.5e+3,0.0,true,false,null,\"x\\\"\\\\\\/\\b\\f\\n\\r\\t\\u00e9\"],\"b\":{\"c\":{}},\"d\":[[],[{}]]}"),
        ("spaced-array", "[ 0 , -0 , 1E5 , 1e-5 , 123.456 , \"\" , { } , [ ] ]"),
        ("batch", "[{\"jsonrpc\":\"2.0\",\"id\":1,\"method\":\"eth_getBalance\",\"params\":[\"0x8ba1f109551bd432803012645ac136ddd64dba72\",\"latest\"]},{\"jsonrpc\":\"2.0\",\"method\":\"eth_subscription\",\"params\":{\"subscription\":\"0x1\",\"result\":{\"n\":1.5}}}]"),
        ("response", "{\"jsonrpc\":\"2.0\",\"id\":9,\"error\":{\"code\":-32602,\"message\":\"invalid argument 0: hex string has odd length\",\"data\":null}}"),
    ];

    public static IReadOnlyList<CorpusCase> Cases { get; } = Build();

    private static List<CorpusCase> Build()
    {
        List<CorpusCase> cases = [];
        void Y(string name, string json) => cases.Add(new CorpusCase(name, Encoding.UTF8.GetBytes(json), Accept: true));
        void N(string name, string json) => cases.Add(new CorpusCase(name, Encoding.UTF8.GetBytes(json), Accept: false));
        void YB(string name, byte[] json) => cases.Add(new CorpusCase(name, json, Accept: true));
        void NB(string name, byte[] json) => cases.Add(new CorpusCase(name, json, Accept: false));

        // Structure.
        Y("structure:empty-object", "{}");
        Y("structure:empty-array", "[]");
        Y("structure:nested-arrays", "[[[[]]]]");
        Y("structure:nested-mixed", "{\"a\":[{\"b\":[]}]}");
        Y("structure:two-members", "{\"a\":1,\"b\":2}");
        Y("structure:spaced", "{ \"a\" : 1 , \"b\" : [ 1 , 2 ] }");
        Y("structure:empty-key", "{\"\":0}");
        Y("structure:duplicate-keys", "{\"a\":1,\"a\":2}");
        Y("structure:surrounding-whitespace", "\n\r\t[]\n ");
        Y("structure:array-of-empties", "[{},[],\"\",0]");
        Y("structure:siblings-after-nested", "{\"a\":{\"b\":[1,{\"c\":2}],\"d\":3},\"e\":[[],[4]]}");
        N("structure:empty-input", "");
        N("structure:whitespace-only", " \t\r\n");
        N("structure:open-array", "[");
        N("structure:open-object", "{");
        N("structure:close-array", "]");
        N("structure:close-object", "}");
        N("structure:array-closed-by-brace", "[}");
        N("structure:object-closed-by-bracket", "{]");
        N("structure:unclosed-inner", "[[]");
        N("structure:extra-close-array", "[]]");
        N("structure:extra-close-object", "{}}");
        N("structure:comma-only-object", "{,}");
        N("structure:comma-only-array", "[,]");
        N("structure:leading-comma", "[,1]");
        N("structure:trailing-comma-array", "[1,]");
        N("structure:trailing-comma-object", "{\"a\":1,}");
        N("structure:double-comma", "[1,,2]");
        N("structure:missing-comma-array", "[1 2]");
        N("structure:missing-comma-object", "{\"a\":1 \"b\":2}");
        N("structure:colon-in-array", "[1:2]");
        N("structure:name-without-value", "{\"a\"}");
        N("structure:colon-without-value", "{\"a\":}");
        N("structure:missing-colon", "{\"a\" 1}");
        N("structure:double-colon", "{\"a\"::1}");
        N("structure:comma-for-colon", "{\"a\",1}");
        N("structure:colon-without-name", "{:1}");
        N("structure:number-name", "{1:1}");
        N("structure:single-quoted-name", "{'a':1}");
        N("structure:unquoted-name", "{a:1}");
        N("structure:second-colon", "{\"a\":1:2}");
        N("structure:member-in-array", "[\"a\":1]");
        N("structure:trailing-garbage", "[]x");
        N("structure:two-roots-spaced", "{} {}");
        N("structure:two-roots-adjacent", "{}[]");
        N("structure:inner-array-closed-by-brace", "{\"a\":[}");
        N("structure:inner-object-closed-by-bracket", "{\"a\":{]}");
        N("structure:truncated-after-comma", "[1,");
        N("structure:truncated-after-name", "{\"a\"");
        N("structure:truncated-after-colon", "{\"a\":");
        N("structure:truncated-object-after-comma", "{\"a\":1,");
        N("structure:lone-comma", ",");
        N("structure:lone-colon", ":");
        N("structure:array-as-name", "{[]:1}");

        // Root scalars and what follows them.
        Y("root:number", "1");
        Y("root:negative", "-1");
        Y("root:zero", "0");
        Y("root:negative-zero", "-0");
        Y("root:exponent", "1.5e3");
        Y("root:string", "\"a\"");
        Y("root:empty-string", "\"\"");
        Y("root:true", "true");
        Y("root:false", "false");
        Y("root:null", "null");
        Y("root:spaced-number", " 1 ");
        N("root:number-then-letter", "1x");
        N("root:two-numbers", "1 2");
        N("root:number-then-slash", "1/");
        N("root:literal-then-letter", "truex");
        N("root:literal-space-letter", "true x");
        N("root:string-then-letter", "\"a\"x");
        N("root:nul", "nul");
        N("root:nulll", "nulll");
        N("root:tru", "tru");
        N("root:fals", "fals");
        N("root:capital-true", "True");
        N("root:upper-null", "NULL");
        N("root:nan", "NaN");
        N("root:infinity", "Infinity");
        N("root:negative-infinity", "-Infinity");
        N("root:undefined", "undefined");
        N("root:single-quoted", "'a'");
        N("root:minus", "-");
        N("root:zero-dot", "0.");
        N("root:bare-exponent", "1e");
        N("root:exponent-sign-only", "1e+");
        N("root:leading-dot", ".5");
        N("root:plus", "+1");
        N("root:leading-zero", "01");

        // Literals in containers.
        Y("literal:true", "[true]");
        Y("literal:false", "[false]");
        Y("literal:null", "[null]");
        Y("literal:all", "[true,false,null]");
        Y("literal:members", "{\"a\":true,\"b\":false,\"c\":null}");
        N("literal:truex", "[truex]");
        N("literal:true1", "[true1]");
        N("literal:nullnull", "[nullnull]");
        N("literal:missing-comma", "[true false]");
        N("literal:tru", "[tru]");
        N("literal:t", "[t]");
        N("literal:f", "[f]");
        N("literal:n", "[n]");
        N("literal:upper", "[TRUE]");
        N("literal:nil", "[nil]");
        N("literal:fals", "[fals]");
        N("literal:mixed-case", "[nulL]");
        N("literal:unclosed", "[true");
        N("literal:truncated", "[nul");
        N("literal:truncated-member", "{\"a\":tru}");

        // Numbers.
        Y("number:zero", "[0]");
        Y("number:negative-zero", "[-0]");
        Y("number:zero-exponent", "[0e0]");
        Y("number:zero-signed-exponent", "[0E+1]");
        Y("number:zero-fraction-exponent", "[0.0e-0]");
        Y("number:fraction", "[1.5]");
        Y("number:negative-fraction-exponent", "[-1.5E-10]");
        Y("number:huge-exponent", "[1e400]");
        Y("number:tiny-exponent", "[1e-400]");
        Y("number:long-integer", "[123456789012345678901234567890]");
        Y("number:upper-e-plus", "[1E+2]");
        Y("number:e-minus", "[1e-2]");
        Y("number:half", "[0.5]");
        Y("number:int-exponent", "[123e45]");
        Y("number:negative-zero-fraction", "[-0.0]");
        Y("number:full-form", "[1.0e+0]");
        Y("number:twenty-e-one", "[20e1]");
        Y("number:negative-int", "[-123]");
        Y("number:list", "[1,2,3]");
        Y("number:spaced", "[ 1 ]");
        Y("number:then-tab", "[1\t]");
        Y("number:then-newline", "[1\n]");
        Y("number:then-return", "[1\r]");
        Y("number:member", "{\"a\":1}");
        Y("number:member-full-form", "{\"a\":-0.5e-5}");
        Y("number:beyond-double-precision", "[9007199254740993]");
        Y("number:small-fraction", "[0.000001]");
        N("number:double-zero", "[00]");
        N("number:negative-double-zero", "[-00]");
        N("number:leading-zero", "[01]");
        N("number:negative-leading-zero", "[-01]");
        N("number:leading-zeros", "[012]");
        N("number:zero-dot", "[0.]");
        N("number:leading-dot", "[.0]");
        N("number:trailing-dot", "[1.]");
        N("number:dot-exponent", "[1.e1]");
        N("number:bare-exponent", "[1e]");
        N("number:exponent-plus-only", "[1e+]");
        N("number:exponent-minus-only", "[1e-]");
        N("number:minus-only", "[-]");
        N("number:plus", "[+1]");
        N("number:exponent-then-letter", "[1.5e3x]");
        N("number:digits-then-letters", "[123abc]");
        N("number:hex", "[0x10]");
        N("number:subtraction", "[1-2]");
        N("number:division", "[1/2]");
        N("number:two-dots", "[1.5.5]");
        N("number:two-exponents", "[1e5e5]");
        N("number:minus-space", "[- 1]");
        N("number:fractional-exponent", "[1e1.5]");
        N("number:zero-bare-exponent", "[0e]");
        N("number:two-dot", "[2.]");
        N("number:minus-letter", "[-a]");
        N("number:double-minus", "[--1]");
        N("number:double-e", "[1ee1]");
        N("number:upper-bare-exponent", "[1E]");
        N("number:dot-e", "[.e1]");
        N("number:inf", "[Inf]");
        N("number:negative-nan", "[-NaN]");
        N("number:underscore", "[1_000]");
        N("number:dotted-version", "[0.1.2]");
        N("number:exponent-two-signs", "[1e+-1]");
        N("number:space-in-digits", "[1 000]");
        N("number:zero-trailing-comma", "[0,]");
        N("number:end-in-array", "[1");
        N("number:end-after-dot-in-array", "[1.");
        N("number:end-after-minus-in-array", "[-");
        N("number:end-in-object", "{\"a\":1");
        N("number:end-fraction-in-array", "[1.5");
        N("number:end-exponent-in-array", "[1e5");
        N("number:negative-then-letter", "[-1x]");
        N("number:dot-dot", "[1.0.]");
        N("number:zero-minus", "[0-1]");
        N("number:plus-inside", "[1+1]");
        N("number:trailing-minus-item", "[1,-]");
        N("number:exponent-then-e", "[1e1e]");
        N("number:then-quote", "[1\"a\"]");
        N("number:then-brace-open", "[1{}]");

        // Strings and escapes.
        Y("string:empty", "[\"\"]");
        Y("string:ascii", "[\"abc\"]");
        Y("string:escaped-quote", "[\"\\\"\"]");
        Y("string:escaped-backslash", "[\"\\\\\"]");
        Y("string:escaped-solidus", "[\"\\/\"]");
        Y("string:control-escapes", "[\"\\b\\f\\n\\r\\t\"]");
        Y("string:u-escape", "[\"\\u0041\"]");
        Y("string:u-escape-mixed-case-hex", "[\"\\u00e9\\u00E9\"]");
        Y("string:surrogate-pair", "[\"\\uD83D\\uDE00\"]");
        Y("string:lone-high-surrogate", "[\"\\uD800\"]");
        Y("string:lone-low-surrogate", "[\"\\uDC00\"]");
        Y("string:two-high-surrogates", "[\"\\uDBFF\\uDBFF\"]");
        Y("string:u-escape-nul", "[\"\\u0000\"]");
        Y("string:u-escape-ffff", "[\"\\uFFFF\"]");
        Y("string:raw-solidus", "[\"a/b\"]");
        Y("string:u-escape-backslash", "[\"\\u005C\"]");
        Y("string:u-escape-quote", "[\"abc\\u0022def\"]");
        Y("string:adjacent-u-escapes", "[\"\\u0061\\u0062\"]");
        Y("string:ends-with-escaped-backslash", "[\"a\\\\\"]");
        Y("string:escaped-backslash-then-quote", "[\"\\\\\\\"\"]");
        Y("string:spaces", "[\"  two  spaces  \"]");
        Y("string:long", "[\"" + new string('a', 10_000) + "\"]");
        Y("string:long-escaped", "[\"" + string.Concat(Enumerable.Repeat("\\n", 2_000)) + "\"]");
        YB("string:two-byte-utf8", [.. "[\""u8, 0xC3, 0xA9, .. "\"]"u8]);
        YB("string:three-byte-utf8", [.. "[\""u8, 0xE2, 0x82, 0xAC, .. "\"]"u8]);
        YB("string:four-byte-utf8", [.. "[\""u8, 0xF0, 0x9F, 0x98, 0x80, .. "\"]"u8]);
        YB("string:raw-del", [.. "[\"a"u8, 0x7F, .. "\"]"u8]);
        N("string:u-escape-short", "[\"\\u12\"]");
        N("string:u-escape-bad-digit", "[\"\\u12G4\"]");
        N("string:u-escape-bad-first-digit", "[\"\\u00G0\"]");
        N("string:u-escape-empty", "[\"\\u\"]");
        N("string:u-escape-plus", "[\"\\u+123\"]");
        N("string:u-escape-space", "[\"\\u 123\"]");
        N("string:u-escape-minus", "[\"\\u-123\"]");
        N("string:second-u-escape-empty", "[\"\\uD83D\\u\"]");
        N("string:x-escape", "[\"\\x41\"]");
        N("string:upper-u-escape", "[\"\\U0041\"]");
        N("string:a-escape", "[\"\\a\"]");
        N("string:zero-escape", "[\"\\0\"]");
        N("string:apostrophe-escape", "[\"\\'\"]");
        N("string:space-escape", "[\"\\ \"]");
        N("string:escaped-closing-quote", "[\"\\\"]");
        N("string:unclosed", "[\"abc]");
        N("string:unclosed-at-end", "[\"abc");
        N("string:lone-quote", "\"");
        N("string:quote-backslash", "\"\\");
        N("string:truncated-u-escape", "\"\\u004");
        N("string:truncated-u-escape-in-array", "[\"\\u004");
        N("string:backslash-at-end", "[\"\\");
        N("string:raw-tab", "[\"tab\there\"]");
        N("string:raw-newline", "[\"new\nline\"]");
        N("string:raw-return", "[\"a\rb\"]");
        N("string:raw-nul", "[\"a\0b\"]");
        NB("string:raw-0x01", [.. "[\"a"u8, 0x01, .. "\"]"u8]);
        NB("string:raw-0x1f", [.. "[\"a"u8, 0x1F, .. "\"]"u8]);
        N("string:missing-comma", "[\"a\" \"b\"]");
        N("string:adjacent-letter", "[\"a\"b]");
        N("string:single-quoted", "['a']");

        // Member names.
        Y("name:u-escape", "{\"\\u0061\":1}");
        Y("name:escaped-quote", "{\"a\\\"b\":1}");
        YB("name:non-ascii", [.. "{\""u8, 0xC3, 0xA9, .. "\":1}"u8]);
        Y("name:whitespace-around-colon", "{\"a\" \t\r\n: \t\r\n1}");
        N("name:x-escape", "{\"a\\x\":1}");
        NB("name:raw-control", [.. "{\"a"u8, 0x01, .. "\":1}"u8]);
        N("name:unclosed", "{\"a");
        N("name:backslash-at-end", "{\"a\\");
        N("name:literal-name", "{true:1}");

        // Comments: none are allowed.
        N("comment:block-before", "/* c */[]");
        N("comment:block-after", "[]/* c */");
        N("comment:block-after-number", "[1/* c */]");
        N("comment:line-before", "// c\n[]");
        N("comment:line-after", "[] // c");
        N("comment:slash-after-root", "[1]/");
        N("comment:hash", "#[]");
        N("comment:block-between-items", "[1,/*c*/2]");
        N("comment:line-after-number", "[1//c\n]");
        N("comment:block-before-colon", "{\"a\"/*c*/:1}");

        // Whitespace: only space, tab, line feed and carriage return.
        Y("whitespace:all-four-before", "\t\n\r []");
        Y("whitespace:crlf-inside", "[\r\n1\r\n]");
        NB("whitespace:form-feed", [0x0C, .. "1"u8]);
        NB("whitespace:vertical-tab", [.. "["u8, 0x0B, .. "1]"u8]);
        NB("whitespace:nbsp", [0xC2, 0xA0, .. "1"u8]);
        NB("whitespace:nul-outside-string", [.. "[1"u8, 0x00, .. "]"u8]);
        NB("whitespace:line-separator", [0xE2, 0x80, 0xA8, .. "[]"u8]);
        NB("whitespace:zero-width-space", [.. "["u8, 0xE2, 0x80, 0x8B, .. "1]"u8]);
        NB("whitespace:ideographic-space", [.. "[1,"u8, 0xE3, 0x80, 0x80, .. "2]"u8]);
        NB("whitespace:form-feed-after-root", [.. "[1]"u8, 0x0C]);
        NB("whitespace:bom", [0xEF, 0xBB, 0xBF, .. "{}"u8]);

        // Invalid UTF-8: rejected by Utf8.IsValid before either tokeniser runs (F1).
        NB("utf8:ff-in-string", [.. "[\""u8, 0xFF, .. "\"]"u8]);
        NB("utf8:overlong-solidus", [.. "[\""u8, 0xC0, 0xAF, .. "\"]"u8]);
        NB("utf8:lone-continuation", [.. "[\""u8, 0x80, .. "\"]"u8]);
        NB("utf8:truncated-sequence", [.. "[\""u8, 0xE2, 0x82, .. "\"]"u8]);
        NB("utf8:encoded-surrogate", [.. "[\""u8, 0xED, 0xA0, 0x80, .. "\"]"u8]);
        NB("utf8:above-max-code-point", [.. "[\""u8, 0xF4, 0x90, 0x80, 0x80, .. "\"]"u8]);
        NB("utf8:ff-outside-string", [.. "["u8, 0xFF, .. "]"u8]);
        NB("utf8:ff-in-name", [.. "{\""u8, 0xFF, .. "\":1}"u8]);

        // Depth, at the reader's default limit of 64.
        foreach (int depth in (int[])[1, 32, 33, 63, 64])
        {
            YB($"depth:arrays-{depth}", Nested.Arrays(depth));
            YB($"depth:objects-{depth}", Nested.Objects(depth));
            YB($"depth:alternating-{depth}", Nested.Alternating(depth));
        }

        foreach (int depth in (int[])[65, 66, 1000])
        {
            NB($"depth:arrays-{depth}", Nested.Arrays(depth));
            NB($"depth:objects-{depth}", Nested.Objects(depth));
            NB($"depth:alternating-{depth}", Nested.Alternating(depth));
        }

        // Size.
        Y("size:many-members", "{" + string.Join(",", Enumerable.Range(0, 1_000).Select(static i => $"\"k{i}\":{i}")) + "}");
        Y("size:many-items", "[" + string.Join(",", Enumerable.Range(0, 10_000).Select(static i => (i % 4) switch
        {
            0 => "1",
            1 => "\"s\"",
            2 => "{}",
            _ => "[true,null]",
        })) + "]");

        // JSON-RPC shapes.
        foreach ((string name, string json) in RpcSeeds)
        {
            Y($"rpc:{name}", json);
        }

        N("rpc:truncated-mid-string", RpcSeeds[1].Json[..60]);
        N("rpc:missing-final-brace", RpcSeeds[1].Json[..^1]);
        N("rpc:batch-trailing-comma", "[" + RpcSeeds[0].Json + "," + RpcSeeds[0].Json + ",]");
        N("rpc:batch-broken-last-item", "[" + RpcSeeds[0].Json + "," + RpcSeeds[0].Json.Replace("\"method\":", "\"method\" ", StringComparison.Ordinal) + "]");
        return cases;
    }
}

/// <summary>Builders for nested documents.</summary>
internal static class Nested
{
    /// <summary><paramref name="depth"/> nested arrays: <c>[[…]]</c>.</summary>
    public static byte[] Arrays(int depth) => [.. Enumerable.Repeat((byte)'[', depth), .. Enumerable.Repeat((byte)']', depth)];

    /// <summary><paramref name="depth"/> nested objects: <c>{"a":{"a":{}}}</c>.</summary>
    public static byte[] Objects(int depth) => Encoding.UTF8.GetBytes(
        string.Concat(Enumerable.Repeat("{\"a\":", depth - 1)) + "{}" + new string('}', depth - 1));

    /// <summary>
    /// <paramref name="depth"/> containers alternating object and array, with a sibling after every child, so the
    /// tokeniser must recover each parent's kind correctly on the way out: <c>{"a":[{"a":[],"z":0},0],"z":0}</c>.
    /// </summary>
    public static byte[] Alternating(int depth)
    {
        var builder = new StringBuilder(depth * 12);
        for (int level = 0; level < depth; level++)
        {
            builder.Append(level % 2 == 0 ? "{\"a\":" : "[");
        }

        builder.Length -= depth % 2 == 1 ? 4 : 0;
        for (int level = depth - 1; level >= 0; level--)
        {
            builder.Append(level % 2 == 0 ? (level == depth - 1 ? "}" : ",\"z\":0}") : (level == depth - 1 ? "]" : ",0]"));
        }

        return Encoding.UTF8.GetBytes(builder.ToString());
    }
}
