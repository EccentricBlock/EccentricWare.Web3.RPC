using System.Text.Json;
using System.Text.Unicode;
using EccentricWare.Web3.RPC.Parsing;

namespace EccentricWare.Web3.RPC.FuzzTests;

/// <summary>
/// Fuzzes <see cref="JsonUnescaper"/> with the input as the bytes between a string token's quotes (spec §6.3, §17.5).
/// </summary>
/// <remarks>
/// Properties, each a crash when violated:
/// <list type="bullet">
/// <item>no exception leaves <see cref="JsonUnescaper.Unescape"/> or <see cref="JsonUnescaper.Validate"/>;</item>
/// <item>nothing is written outside the destination: guard bytes on both sides keep their canary value, for
/// destinations of the source length, the decoded length and shorter;</item>
/// <item>a destination of the source length never reports <see cref="JsonUnescapeStatus.DestinationTooSmall"/>, and
/// <c>written</c> is at most the destination length on success and 0 on failure;</item>
/// <item>results are deterministic: a second decode gives the same status, length and bytes;</item>
/// <item><see cref="JsonUnescaper.Validate"/> agrees with <see cref="JsonUnescaper.Unescape"/>;</item>
/// <item>in-place decoding gives the out-of-place result;</item>
/// <item>valid UTF-8 in gives valid UTF-8 out (no lone surrogate, no U+FFFD substitution needed);</item>
/// <item>where <see cref="Utf8JsonReader"/> can serve as an oracle (valid UTF-8, no control bytes, one whole string
/// token), it accepts exactly the inputs the unescaper accepts and decodes them to the same bytes.</item>
/// </list>
/// </remarks>
internal static class UnescaperTarget
{
    private const int Guard = 32;
    private const byte Canary = 0xA5;

    private static byte[] _guarded = new byte[1024 + (2 * Guard)];
    private static byte[] _first = new byte[1024];
    private static byte[] _inPlace = new byte[1024];
    private static byte[] _quoted = new byte[1024];
    private static byte[] _oracle = new byte[1024];

    public static void Run(ReadOnlySpan<byte> source)
    {
        EnsureCapacity(source.Length);

        // The full-size destination: the documented bound, so DestinationTooSmall is impossible.
        JsonUnescapeStatus status = UnescapeGuarded(source, source.Length, out int written, out ReadOnlySpan<byte> output);
        FuzzPropertyException.Check(status != JsonUnescapeStatus.DestinationTooSmall, "A destination of source.Length bytes reported DestinationTooSmall.");
        FuzzPropertyException.Check(status is JsonUnescapeStatus.Success or JsonUnescapeStatus.InvalidEscape, $"Undefined status {status}.");
        output.CopyTo(_first);
        ReadOnlySpan<byte> first = _first.AsSpan(0, written);

        // Deterministic.
        JsonUnescapeStatus again = UnescapeGuarded(source, source.Length, out int writtenAgain, out ReadOnlySpan<byte> outputAgain);
        FuzzPropertyException.Check(again == status && writtenAgain == written && outputAgain.SequenceEqual(first), "A second decode differs.");

        // Validate is Unescape without output.
        JsonUnescapeStatus validated = JsonUnescaper.Validate(source);
        FuzzPropertyException.Check(validated == status, $"Validate gave {validated}, Unescape gave {status}.");

        if (status == JsonUnescapeStatus.Success)
        {
            CheckShorterDestinations(source, written, first);
            FuzzPropertyException.Check(source.Contains((byte)'\\') || first.SequenceEqual(source), "A source without escapes did not decode to itself.");
            FuzzPropertyException.Check(!Utf8.IsValid(source) || Utf8.IsValid(first), "Valid UTF-8 decoded to invalid UTF-8.");
        }
        else
        {
            // A shorter destination may stop earlier, but can never turn a failure into success.
            JsonUnescapeStatus shorter = UnescapeGuarded(source, source.Length / 2, out int shorterWritten, out _);
            FuzzPropertyException.Check(shorter != JsonUnescapeStatus.Success && shorterWritten == 0, $"A half-size destination gave {shorter} for an invalid source.");
        }

        CheckInPlace(source, status, first);
        CheckAgainstReader(source, status, first);
    }

    // Decodes into a destination of destinationLength bytes with canary guards on both sides, and checks the guards.
    private static JsonUnescapeStatus UnescapeGuarded(ReadOnlySpan<byte> source, int destinationLength, out int written, out ReadOnlySpan<byte> output)
    {
        Span<byte> region = _guarded.AsSpan(0, destinationLength + (2 * Guard));
        region.Fill(Canary);
        Span<byte> destination = region.Slice(Guard, destinationLength);
        JsonUnescapeStatus status = JsonUnescaper.Unescape(source, destination, out written);

        FuzzPropertyException.Check(
            !region[..Guard].ContainsAnyExcept(Canary) && !region[(Guard + destinationLength)..].ContainsAnyExcept(Canary),
            $"A write landed outside a {destinationLength}-byte destination.");
        FuzzPropertyException.Check(
            status == JsonUnescapeStatus.Success ? written >= 0 && written <= destinationLength : written == 0,
            $"written is {written} for status {status} and a {destinationLength}-byte destination.");
        output = destination[..written];
        return status;
    }

    private static void CheckShorterDestinations(ReadOnlySpan<byte> source, int decodedLength, ReadOnlySpan<byte> decoded)
    {
        JsonUnescapeStatus exact = UnescapeGuarded(source, decodedLength, out int exactWritten, out ReadOnlySpan<byte> exactOutput);
        FuzzPropertyException.Check(
            exact == JsonUnescapeStatus.Success && exactWritten == decodedLength && exactOutput.SequenceEqual(decoded),
            $"A destination of exactly the decoded length ({decodedLength}) gave {exact}.");

        foreach (int length in (ReadOnlySpan<int>)[decodedLength - 1, decodedLength / 2, 0])
        {
            if (length < 0 || length >= decodedLength)
            {
                continue;
            }

            JsonUnescapeStatus status = UnescapeGuarded(source, length, out _, out _);
            FuzzPropertyException.Check(status == JsonUnescapeStatus.DestinationTooSmall, $"A {length}-byte destination for {decodedLength} decoded bytes gave {status}.");
        }
    }

    private static void CheckInPlace(ReadOnlySpan<byte> source, JsonUnescapeStatus expected, ReadOnlySpan<byte> decoded)
    {
        Span<byte> buffer = _inPlace.AsSpan(0, source.Length);
        source.CopyTo(buffer);
        JsonUnescapeStatus status = JsonUnescaper.Unescape(buffer, buffer, out int written);
        FuzzPropertyException.Check(
            status == expected && written == decoded.Length && buffer[..written].SequenceEqual(decoded),
            $"In-place decoding gave {status} ({written} bytes), out of place gave {expected} ({decoded.Length} bytes).");
    }

    // Differential against System.Text.Json, for sources it reads as exactly one string token. The reader validates
    // escapes in Read and surrogate pairing in CopyString; both report failure by throwing.
    private static void CheckAgainstReader(ReadOnlySpan<byte> source, JsonUnescapeStatus status, ReadOnlySpan<byte> decoded)
    {
        if (!Utf8.IsValid(source) || source.IndexOfAnyInRange((byte)0x00, (byte)0x1F) >= 0)
        {
            return;
        }

        Span<byte> quoted = _quoted.AsSpan(0, source.Length + 2);
        quoted[0] = (byte)'"';
        source.CopyTo(quoted[1..]);
        quoted[^1] = (byte)'"';

        bool accepted;
        int length = 0;
        try
        {
            var reader = new Utf8JsonReader(quoted, isFinalBlock: true, state: default);
            accepted = reader.Read() && reader.TokenType == JsonTokenType.String;
            if (accepted && reader.BytesConsumed != quoted.Length)
            {
                // An unescaped quote inside the source ended the token early; the tokeniser never passes such a source.
                return;
            }

            if (accepted)
            {
                length = reader.CopyString(_oracle);
            }
        }
        catch (JsonException)
        {
            accepted = false;
        }
        catch (InvalidOperationException)
        {
            accepted = false;
        }

        FuzzPropertyException.Check(accepted == (status == JsonUnescapeStatus.Success), $"Utf8JsonReader accepted: {accepted}; JsonUnescaper gave {status}.");
        FuzzPropertyException.Check(!accepted || _oracle.AsSpan(0, length).SequenceEqual(decoded), "Utf8JsonReader decoded different bytes.");
    }

    private static void EnsureCapacity(int sourceLength)
    {
        if (_first.Length >= sourceLength + 2)
        {
            return;
        }

        int size = (int)Math.Min(Array.MaxLength, Math.Max((long)sourceLength + 2, _first.Length * 2L));
        _guarded = new byte[size + (2 * Guard)];
        _first = new byte[size];
        _inPlace = new byte[size];
        _quoted = new byte[size];
        _oracle = new byte[size];
    }
}
