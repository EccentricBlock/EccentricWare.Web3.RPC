using System.Text;
using EccentricWare.Web3.RPC.Parsing;

namespace EccentricWare.Web3.RPC.Tests.Parser;

/// <summary>The canonical id form behind <c>DuplicateId</c> (§10.3, §20 DR14), checked byte for byte.</summary>
[TestClass]
public sealed class BatchIdsTests
{
    [TestMethod]
    [DataRow("0", RpcIdKind.Integer, "d0")]
    [DataRow("-0", RpcIdKind.Integer, "d0")]
    [DataRow("0.000e-5", RpcIdKind.Number, "d0")]
    [DataRow("1", RpcIdKind.Integer, "d1e0")]
    [DataRow("-1", RpcIdKind.Integer, "d-1e0")]
    [DataRow("100", RpcIdKind.Integer, "d1e2")]
    [DataRow("10.50", RpcIdKind.Number, "d105e-1")]
    [DataRow("0.001", RpcIdKind.Number, "d1e-3")]
    [DataRow("1E+2", RpcIdKind.Number, "d1e2")]
    [DataRow("1e0002", RpcIdKind.Number, "d1e2")]
    [DataRow("120e-1", RpcIdKind.Number, "d12e0")]
    [DataRow("9223372036854775807", RpcIdKind.Integer, "d9223372036854775807e0")]
    [DataRow("1e999999999999999999", RpcIdKind.Number, "d1e999999999999999999")]
    [DataRow("10e999999999999999999", RpcIdKind.Number, "d1e1000000000000000000")]
    [DataRow("0.1e1000000000000000000", RpcIdKind.Number, "d1e999999999999999999")]
    [DataRow("0.01e-1000000000000000000", RpcIdKind.Number, "d1e-1000000000000000002")]
    [DataRow("1000e-1000000000000000003", RpcIdKind.Number, "d1e-1000000000000000000")]
    [DataRow("1e00000000000000000000000000001", RpcIdKind.Number, "d1e1")]
    [DataRow("\"a\\u0062\"", RpcIdKind.String, "sab")]
    [DataRow("\"\"", RpcIdKind.String, "s")]
    [DataRow("null", RpcIdKind.Null, "n")]
    public void Canonicalise_WritesTheNormalForm(string token, RpcIdKind kind, string expected)
    {
        byte[] raw = Encoding.UTF8.GetBytes(token);
        byte[] destination = new byte[BatchIds.CanonicalCapacity(raw.Length)];
        int written = BatchIds.Canonicalise(raw, kind, destination);
        Assert.AreEqual(expected, Encoding.UTF8.GetString(destination, 0, written));
    }

    [TestMethod]
    [DataRow("1x", RpcIdKind.Number)]
    [DataRow(".5", RpcIdKind.Number)]
    [DataRow("1.", RpcIdKind.Number)]
    [DataRow("1e", RpcIdKind.Number)]
    [DataRow("\"\\uD800\"", RpcIdKind.String)]
    public void TokensThatDoNotMatchTheirKind_StayRawUnderTheirOwnTag(string token, RpcIdKind kind)
    {
        // Unreachable for exposed ids; the raw tag keeps such a token from equalling any canonical form.
        byte[] raw = Encoding.UTF8.GetBytes(token);
        byte[] destination = new byte[BatchIds.CanonicalCapacity(raw.Length)];
        int written = BatchIds.Canonicalise(raw, kind, destination);
        Assert.AreEqual("r" + token, Encoding.UTF8.GetString(destination, 0, written));
    }

    [TestMethod]
    public void LongestTokens_FitTheCapacity()
    {
        // Worst cases for the bound: every digit significant, and an exponent that gains a digit.
        string[] tokens =
        [
            "-" + new string('9', 60) + "." + new string('9', 60) + "e-" + new string('9', 4),
            "0." + new string('0', 100) + "1e-" + new string('9', 25),
            "9e" + new string('9', 125),
        ];
        foreach (string token in tokens)
        {
            byte[] raw = Encoding.UTF8.GetBytes(token);
            byte[] destination = new byte[BatchIds.CanonicalCapacity(raw.Length)];
            int written = BatchIds.Canonicalise(raw, RpcIdKind.Number, destination);
            Assert.IsGreaterThan(2, written);
            Assert.AreEqual((byte)'d', destination[0]);
        }
    }
}
