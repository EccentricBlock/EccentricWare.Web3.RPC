using EccentricWare.Web3.RPC.Parsing;

namespace EccentricWare.Web3.RPC.Tests.Walk;

/// <summary>One walk input.</summary>
internal sealed record WalkVector(string Name, byte[] Payload, RpcParserOptions Options);

/// <summary>
/// The shared corpus for the allocation, exception and id-contract tests: every status the single-message walk can
/// report, every profile row in each direction, the reference-implementation vectors and each limit at and past its boundary.
/// </summary>
internal static class WalkVectors
{
    public static IReadOnlyList<WalkVector> All { get; } = Build();

    private static List<WalkVector> Build()
    {
        RpcParserOptions s = TestProfiles.Strict;
        RpcParserOptions c = TestProfiles.Compatible;
        RpcParserOptions p = TestProfiles.Permissive;
        RpcParserOptions geth = c with { Dialect = RpcDialect.Geth };
        RpcParserOptions deep = TestProfiles.WithLimits(s, l => l with { MaxDepth = 100, MaxDepthCeiling = 100 });
        RpcParserOptions noArena = TestProfiles.WithLimits(c, l => l with { MaxArenaBytes = 0 });
        RpcParserOptions small = TestProfiles.WithLimits(s, l => l with { MaxPayloadBytes = 64 });
        string keys30 = string.Join(",", Enumerable.Range(0, 30).Select(i => $"\"k{i}\":{i}"));
        string members65 = string.Concat(Enumerable.Range(0, 62).Select(i => $",\"u{i}\":0"));
        string params17 = "[" + string.Join(",", Enumerable.Range(0, 17)) + "]";
        byte[] bom = [0xEF, 0xBB, 0xBF];

        var list = new List<WalkVector>();
        void Add(string name, string json, RpcParserOptions options) => list.Add(new(name, TestPayloads.Utf8(json), options));
        void AddBytes(string name, byte[] payload, RpcParserOptions options) => list.Add(new(name, payload, options));

        // Valid requests and notifications.
        Add("eth_blockNumber", """{"jsonrpc":"2.0","id":1,"method":"eth_blockNumber","params":[]}""", s);
        Add("eth_call", """{"jsonrpc":"2.0","id":42,"method":"eth_call","params":[{"from":"0x0000000000000000000000000000000000000001","to":"0x0000000000000000000000000000000000000002","data":"0xa9059cbb"},"latest"]}""", s);
        Add("eth_sendRawTransaction", "{\"jsonrpc\":\"2.0\",\"id\":\"tx\",\"method\":\"eth_sendRawTransaction\",\"params\":[\"0x" + new string('a', 2048) + "\"]}", s);
        Add("notification", """{"jsonrpc":"2.0","method":"eth_subscribe","params":["newHeads"]}""", s);
        Add("params object", """{"jsonrpc":"2.0","id":1,"method":"m","params":{"a":1}}""", s);
        Add("no params", """{"jsonrpc":"2.0","id":1,"method":"m"}""", s);
        Add("string id escaped", "{\"jsonrpc\":\"2.0\",\"id\":\"a\\u0041\\n\",\"method\":\"m\"}", s);
        Add("integer ids", """{"jsonrpc":"2.0","id":-9223372036854775808,"method":"m"}""", s);
        Add("big id", """{"jsonrpc":"2.0","id":18446744073709551616,"method":"m"}""", s);
        Add("deferred params", """{"params":[1,[2,[3]],{"a":{"b":1}}],"jsonrpc":"2.0","id":1,"method":"m"}""", s);
        Add("hashed keys", "{\"jsonrpc\":\"2.0\",\"id\":1,\"method\":\"m\",\"params\":[{" + keys30 + "}]}", s);
        Add("depth 32", "{\"jsonrpc\":\"2.0\",\"id\":1,\"method\":\"m\",\"params\":" + WalkKit.Nest(31) + "}", s);
        Add("depth 100", "{\"params\":" + WalkKit.Nest(99) + ",\"jsonrpc\":\"2.0\",\"id\":1,\"method\":\"m\"}", deep);
        Add("surrogate pair key", "{\"jsonrpc\":\"2.0\",\"id\":1,\"method\":\"m\",\"params\":[{\"\\ud83d\\ude00\":1}]}", s);
        Add("escaped exact envelope key", "{\"jsonrpc\":\"2.0\",\"id\":1,\"\\u006dethod\":\"m\"}", s);
        Add("geth fold rune", """{"jsonrpc":"2.0","id":1,"method":"m","xſ":1}""", geth);

        // Envelope-level profile rows, rejected and allowed.
        AddBytes("bom strict", [.. bom, .. TestPayloads.Utf8("""{"jsonrpc":"2.0","id":1,"method":"m"}""")], s);
        AddBytes("bom compatible", [.. bom, .. TestPayloads.Utf8("""{"jsonrpc":"2.0","id":1,"method":"m"}""")], c);
        foreach (RpcParserOptions o in new[] { s, c, p })
        {
            string profile = o == s ? "strict" : o == c ? "compatible" : "permissive";
            Add("jsonrpc missing " + profile, """{"id":1,"method":"m"}""", o);
            Add("jsonrpc 1.0 " + profile, """{"jsonrpc":"1.0","id":1,"method":"m"}""", o);
            Add("unknown member " + profile, """{"jsonrpc":"2.0","id":1,"method":"m","x":{"y":[1]}}""", o);
            Add("escaped method " + profile, "{\"jsonrpc\":\"2.0\",\"id\":1,\"method\":\"eth_s\\u0065ndRawTransaction\"}", o);
            Add("method not ascii " + profile, """{"jsonrpc":"2.0","id":1,"method":"eth call"}""", o);
            Add("params null " + profile, """{"jsonrpc":"2.0","id":1,"method":"m","params":null}""", o);
            Add("params scalar " + profile, """{"jsonrpc":"2.0","id":1,"method":"m","params":"0x1"}""", o);
            Add("id null " + profile, """{"jsonrpc":"2.0","id":null,"method":"m"}""", o);
            Add("id 1.5 " + profile, """{"jsonrpc":"2.0","id":1.5,"method":"m"}""", o);
            Add("opaque fold duplicate " + profile, """{"jsonrpc":"2.0","id":1,"method":"m","params":[{"tracer":"a","Tracer":"b"}]}""", o);
        }

        // Invariants and message statuses.
        Add("duplicate member", """{"jsonrpc":"2.0","id":1,"method":"m","id":2}""", s);
        Add("F10 method null", """{"method":"eth_sendRawTransaction","method":null}""", s);
        Add("duplicate key nested", """{"jsonrpc":"2.0","id":1,"method":"m","params":[[{"a":1,"a":2}]]}""", s);
        Add("folded member Method", """{"jsonrpc":"2.0","id":1,"method":"m","Method":"x"}""", s);
        Add("folded member paramſ", """{"jsonrpc":"2.0","id":1,"method":"m","paramſ":[]}""", s);
        Add("folded member ID", """{"jsonrpc":"2.0","ID":1,"method":"m"}""", s);
        Add("non-ascii key", """{"jsonrpc":"2.0","id":1,"method":"m","é":1}""", c);
        Add("invalid escape key", "{\"\\uDC00abc\":1}", s);
        Add("invalid escape nested key", "{\"jsonrpc\":\"2.0\",\"id\":1,\"method\":\"m\",\"params\":[{\"\\uD800\":1}]}", s);
        Add("invalid escape method", "{\"jsonrpc\":\"2.0\",\"id\":1,\"method\":\"\\uD800\"}", c);
        Add("invalid escape id", "{\"jsonrpc\":\"2.0\",\"id\":\"\\uDC00\",\"method\":\"m\"}", s);
        Add("invalid escape jsonrpc", "{\"jsonrpc\":\"\\uDC00\",\"id\":1,\"method\":\"m\"}", s);
        Add("invalid id object", """{"jsonrpc":"2.0","id":{"method":"eth_call"},"method":"eth_sendRawTransaction","params":["0x02"]}""", s);
        Add("invalid id bool", """{"jsonrpc":"2.0","id":true,"method":"m"}""", s);
        Add("invalid method object", """{"method":{"method":"eth_call"},"id":1}""", c);
        Add("empty method", """{"jsonrpc":"2.0","id":-5,"method":""}""", s);
        Add("missing method", """{"jsonrpc":"2.0","id":1}""", s);
        Add("forbidden error", """{"jsonrpc":"2.0","id":1,"method":"eth_call","error":{"code":"1"}}""", s);
        Add("forbidden result", """{"jsonrpc":"2.0","id":1,"method":"eth_call","result":"0x1"}""", p);
        Add("duplicate params", """{"jsonrpc":"2.0","id":1,"method":"m","params":[1],"params":[2]}""", s);
        Add("multi-defect", "{\"\\uDC00\":1,\"Method\":2,\"x\":3,\"id\":null,\"method\":\"a b\",\"params\":5,\"result\":1}", s);

        // Limits.
        Add("too many members", "{\"jsonrpc\":\"2.0\",\"id\":1,\"method\":\"m\"" + members65 + "}", c);
        Add("key too long", "{\"jsonrpc\":\"2.0\",\"id\":1,\"method\":\"m\",\"params\":[{\"" + new string('k', 1025) + "\":1}]}", s);
        Add("id too long", "{\"jsonrpc\":\"2.0\",\"id\":\"" + new string('i', 200) + "\",\"method\":\"m\"}", s);
        Add("method too long", "{\"jsonrpc\":\"2.0\",\"id\":1,\"method\":\"" + new string('m', 129) + "\"}", s);
        Add("params limit inline", "{\"jsonrpc\":\"2.0\",\"id\":1,\"method\":\"m\",\"params\":" + params17 + "}", s);
        Add("params limit deferred", "{\"params\":" + params17 + ",\"jsonrpc\":\"2.0\",\"id\":1,\"method\":\"m\"}", s);
        Add("arena exhausted", "{\"jsonrpc\":\"2.0\",\"id\":1,\"method\":\"\\u0061\"}", noArena);
        Add("payload too large", """{"jsonrpc":"2.0","id":1,"method":"m","params":[1,2,3,4,5,6,7,8,9]}""", small);

        // Payload-level failures.
        Add("empty", string.Empty, s);
        Add("whitespace", " \r\n", s);
        AddBytes("invalid utf8", [.. TestPayloads.Utf8("{\"jsonrpc\":\"2.0\",\"id\":1,\"method\":\"m\",\"params\":[\""), 0xC0, 0xAF, .. TestPayloads.Utf8("\"]}")], s);
        Add("invalid json comma", """{"jsonrpc":"2.0","id":1,"method":"m",}""", s);
        Add("invalid json truncated", """{"jsonrpc":"2.0","id":1,"method":"m","params":[1""", s);
        Add("invalid json number", """{"jsonrpc":"2.0","id":01,"method":"m"}""", s);
        Add("invalid json escape", "{\"jsonrpc\":\"2.0\",\"id\":1,\"method\":\"\\x\"}", s);
        Add("depth 33", "{\"jsonrpc\":\"2.0\",\"id\":1,\"method\":\"m\",\"params\":" + WalkKit.Nest(32) + "}", s);
        Add("depth 1000", "{\"jsonrpc\":\"2.0\",\"id\":1,\"method\":\"m\",\"params\":" + WalkKit.Nest(1000) + "}", s);
        Add("batch root truncated", "[{\"jsonrpc\":\"2.0\",\"id\":1", c);
        Add("trailing garbage", """{"jsonrpc":"2.0","id":1,"method":"m"}garbage""", c);
        Add("trailing object", """{"jsonrpc":"2.0","id":1,"method":"m"}{"jsonrpc":"2.0","id":2,"method":"m"}""", p);
        Add("scalar root", "\"eth_call\"", s);
        Add("batch root", """[{"jsonrpc":"2.0","id":1,"method":"m"}]""", c);
        return list;
    }
}
