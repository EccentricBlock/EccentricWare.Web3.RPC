using System.Text.Json;
using System.Text.Unicode;
using BenchmarkDotNet.Attributes;

namespace EccentricWare.Web3.RPC.Benchmarks.Baselines;

/// <summary>
/// Cost of rejecting malformed input (input for risk R1; §18 target of at most 12 µs per rejection).
/// <see cref="ReaderWalkCatchingJsonException"/> measures Utf8JsonReader's own JsonException path.
/// <see cref="Utf8ValidateThenReaderWalk"/> adds the <c>Utf8.IsValid</c> pre-check of the §18 baseline.
/// Utf8JsonReader.Read() does not validate UTF-8 inside strings or property names, so the reader
/// alone accepts <see cref="MalformedCase.BadUtf8InString"/>; only the pre-check rejects it.
/// </summary>
[MemoryDiagnoser]
public class MalformedInputBaselines
{
    private byte[] _payload = [];

    [Params(
        MalformedCase.Truncated,
        MalformedCase.TrailingContent,
        MalformedCase.BadUtf8InString,
        MalformedCase.BadUtf8Structural,
        MalformedCase.DeepNesting)]
    public MalformedCase Case { get; set; }

    [GlobalSetup]
    public void Setup()
    {
        _payload = BaselinePayloads.Get(Case);

        // Guard the measured behaviour so a runtime change cannot silently alter what a row means.
        bool readerShouldAccept = Case == MalformedCase.BadUtf8InString;
        if (ReaderWalkCatchingJsonException() != readerShouldAccept)
        {
            throw new InvalidOperationException($"{Case}: Utf8JsonReader no longer behaves as documented.");
        }

        if (Utf8ValidateThenReaderWalk())
        {
            throw new InvalidOperationException($"{Case}: payload was accepted.");
        }
    }

    /// <summary>Returns true when the reader walks the whole payload, false on a JsonException.</summary>
    [Benchmark]
    public bool ReaderWalkCatchingJsonException()
    {
        try
        {
            var reader = new Utf8JsonReader(_payload);
            while (reader.Read())
            {
            }

            return true;
        }
        catch (JsonException)
        {
            return false;
        }
    }

    /// <summary>Returns true when the payload is valid UTF-8 and the reader walks all of it.</summary>
    [Benchmark]
    public bool Utf8ValidateThenReaderWalk() => Utf8.IsValid(_payload) && ReaderWalkCatchingJsonException();
}
