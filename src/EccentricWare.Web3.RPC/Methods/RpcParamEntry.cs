namespace EccentricWare.Web3.RPC.Methods;

/// <summary>One position in an <see cref="RpcParamSchema"/>.</summary>
/// <param name="Kind">The parameter's kind.</param>
/// <param name="Optional"><see langword="true"/> when a request may omit the parameter. Optional entries must come last.</param>
public readonly record struct RpcParamEntry(RpcParamKind Kind, bool Optional = false);
