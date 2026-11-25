namespace EccentricWare.Web3.RPC;

/// <summary>The direction a payload travels.</summary>
public enum RpcDirection : byte
{
    /// <summary>A request payload, sent by a client to a node.</summary>
    ClientToServer = 1,

    /// <summary>A response or server notification, sent by a node to a client.</summary>
    ServerToClient = 2,
}
