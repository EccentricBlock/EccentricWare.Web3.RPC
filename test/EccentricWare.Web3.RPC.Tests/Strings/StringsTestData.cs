using System.Text;

namespace EccentricWare.Web3.RPC.Tests.Strings;

internal static class StringsTestData
{
    // Raw JSON key content keeps its backslashes: write Utf8("t\\u006f") or Utf8(@"a\n") for the escaped key text.
    public static byte[] Utf8(string text) => Encoding.UTF8.GetBytes(text);

    public static string Hex(ReadOnlySpan<byte> bytes) => Convert.ToHexString(bytes);

    // Appendix B known-key tables.
    public static readonly string[][] AppendixBTables =
    [
        ["jsonrpc", "id", "method", "params", "result", "error"],
        ["code", "message", "data"],
        ["from", "to", "gas", "gasPrice", "maxFeePerGas", "maxPriorityFeePerGas", "maxFeePerBlobGas", "value", "nonce", "data", "input",
            "accessList", "chainId", "blobVersionedHashes", "blobs", "commitments", "proofs", "authorizationList", "type"],
        ["fromBlock", "toBlock", "blockHash", "address", "topics"],
        ["blockNumber", "blockHash", "requireCanonical"],
        ["address", "storageKeys"],
        ["chainId", "address", "nonce", "yParity", "r", "s"],
        ["balance", "nonce", "code", "state", "stateDiff", "movePrecompileToAddress"],
        ["number", "difficulty", "time", "gasLimit", "feeRecipient", "prevRandao", "baseFeePerGas", "blobBaseFee", "beaconRoot", "withdrawals"],
        ["index", "validatorIndex", "address", "amount"],
        ["blockStateCalls", "traceTransfers", "validation", "returnFullTransactions"],
        ["blockOverrides", "stateOverrides", "calls"],
        ["types", "primaryType", "domain", "message"],
        ["name", "type"],
        ["name", "version", "chainId", "verifyingContract", "salt"],
        ["subscription", "result"],
        ["tracer", "timeout", "tracerConfig", "enableMemory", "disableStack", "disableStorage", "enableReturnData", "limit", "overrides"],
        ["tracer", "timeout", "tracerConfig", "enableMemory", "disableStack", "disableStorage", "enableReturnData", "limit", "overrides",
            "stateOverrides", "blockOverrides", "txIndex"],
    ];

    public static readonly string[] Envelope = AppendixBTables[0];

    public static readonly string[] CallObject = AppendixBTables[2];
}
