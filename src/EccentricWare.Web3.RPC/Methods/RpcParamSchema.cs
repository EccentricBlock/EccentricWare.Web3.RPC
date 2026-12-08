using System.Diagnostics.CodeAnalysis;
using EccentricWare.Web3.RPC.Fields;

namespace EccentricWare.Web3.RPC.Methods;

/// <summary>
/// The ordered positional parameters of a method (§9.2). Optional entries always come last, so
/// <see cref="MinCount"/> is the number of leading required entries and <see cref="MaxCount"/> is the number of entries.
/// Two schemas are equal when their entries are equal in order.
/// </summary>
public sealed class RpcParamSchema : IEquatable<RpcParamSchema>
{
    private const byte FirstSolanaKind = 200;
    private const byte LastSolanaKind = 239;

    private readonly RpcParamEntry[] _entries;

    /// <summary>Creates a schema from <paramref name="entries"/>, copying them.</summary>
    /// <param name="entries">The positions in order. Pass none for a method that takes no parameters.</param>
    /// <exception cref="ArgumentException">A required entry follows an optional one.</exception>
    /// <exception cref="ArgumentOutOfRangeException">
    /// There are more than 255 entries (positions 0 to 254; <see cref="RpcField.NotPositional"/> is reserved),
    /// or an entry's kind is neither defined nor in the reserved Solana range 200 to 239.
    /// </exception>
    public RpcParamSchema(params ReadOnlySpan<RpcParamEntry> entries)
    {
        if (entries.Length > RpcField.NotPositional)
        {
            throw new ArgumentOutOfRangeException(nameof(entries), entries.Length, "A schema has at most 255 positions.");
        }

        int minCount = entries.Length;
        for (int i = 0; i < entries.Length; i++)
        {
            RpcParamEntry entry = entries[i];
            if (!IsKnownKind(entry.Kind))
            {
                throw new ArgumentOutOfRangeException(nameof(entries), entry.Kind, $"Entry {i} has an undefined parameter kind.");
            }

            if (entry.Optional)
            {
                minCount = Math.Min(minCount, i);
            }
            else if (minCount < i)
            {
                throw new ArgumentException($"Entry {i} is required but follows the optional entry {minCount}.", nameof(entries));
            }
        }

        _entries = entries.ToArray();
        MinCount = minCount;
    }

    /// <summary>The positions in order.</summary>
    public ReadOnlySpan<RpcParamEntry> Entries => _entries;

    /// <summary>The number of leading required entries.</summary>
    public int MinCount { get; }

    /// <summary>The number of entries.</summary>
    public int MaxCount => _entries.Length;

    /// <inheritdoc/>
    public bool Equals([NotNullWhen(true)] RpcParamSchema? other) =>
        other is not null && _entries.AsSpan().SequenceEqual(other._entries);

    /// <inheritdoc/>
    public override bool Equals([NotNullWhen(true)] object? obj) => Equals(obj as RpcParamSchema);

    /// <inheritdoc/>
    public override int GetHashCode()
    {
        HashCode hash = default;
        foreach (RpcParamEntry entry in _entries)
        {
            hash.Add(entry);
        }

        return hash.ToHashCode();
    }

    private static bool IsKnownKind(RpcParamKind kind) =>
        Enum.IsDefined(kind) || (byte)kind is >= FirstSolanaKind and <= LastSolanaKind;
}
