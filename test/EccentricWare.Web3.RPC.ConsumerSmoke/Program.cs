using EccentricWare.Web3.DataTypes;

// P0: the library has no public types yet. DataTypes reaches this app only through the
// EccentricWare.Web3.RPC package, so this line proves the package graph restored.
if (!uint256.TryParse("0x1a", null, out var value) || (ulong)value != 26UL)
{
    Console.Error.WriteLine("uint256 parse failed");
    return 1;
}

Console.WriteLine($"uint256 parse: {(ulong)value}");
return 0;
