namespace EccentricWare.Web3.RPC.Diagnostics;

/// <summary>The severity of an event. The values match <c>Microsoft.Extensions.Logging.LogLevel</c>.</summary>
public enum RpcEventLevel : byte
{
    /// <summary>Detailed tracing.</summary>
    Trace = 0,

    /// <summary>Debugging detail.</summary>
    Debug = 1,

    /// <summary>Normal operation.</summary>
    Information = 2,

    /// <summary>Unusual input or conditions the library handled.</summary>
    Warning = 3,

    /// <summary>A failed operation.</summary>
    Error = 4,

    /// <summary>A failure that needs immediate attention.</summary>
    Critical = 5,
}
