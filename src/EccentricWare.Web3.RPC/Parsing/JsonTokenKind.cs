namespace EccentricWare.Web3.RPC.Parsing;

/// <summary>
/// The kind of token <see cref="JsonTokenizer"/> stopped on. The value-start kinds (<see cref="String"/> to
/// <see cref="StartArray"/>) have the same numeric values as <see cref="RpcTokenKind"/>, so
/// <see cref="JsonTokenizer.ValueKind"/> is a cast.
/// </summary>
internal enum JsonTokenKind : byte
{
    /// <summary>No token: before the first <see cref="JsonTokenizer.Read"/>, or after an error.</summary>
    None = 0,

    /// <summary>A string value. <see cref="JsonTokenizer.ValueSpan"/> excludes the quotes and is still escaped.</summary>
    String = RpcTokenKind.String,

    /// <summary>A number value.</summary>
    Number = RpcTokenKind.Number,

    /// <summary>The literal <c>true</c>.</summary>
    True = RpcTokenKind.True,

    /// <summary>The literal <c>false</c>.</summary>
    False = RpcTokenKind.False,

    /// <summary>The literal <c>null</c>.</summary>
    Null = RpcTokenKind.Null,

    /// <summary>The <c>{</c> that opens an object.</summary>
    StartObject = RpcTokenKind.Object,

    /// <summary>The <c>[</c> that opens an array.</summary>
    StartArray = RpcTokenKind.Array,

    /// <summary>The <c>}</c> that closes an object.</summary>
    EndObject = 8,

    /// <summary>The <c>]</c> that closes an array.</summary>
    EndArray = 9,

    /// <summary>A member name. The token consumes the following <c>:</c>, as <c>Utf8JsonReader</c> does.</summary>
    PropertyName = 10,
}
