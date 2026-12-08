using System.Runtime.InteropServices;
using SharpFuzz;

namespace EccentricWare.Web3.RPC.FuzzTests;

/// <summary>
/// Entry point for the fuzz targets (spec §17.5). Under libfuzzer-dotnet it serves inputs to the named target; run on
/// its own, it replays files, so a crash input reproduces with its stack trace.
/// </summary>
internal static class Program
{
    private const string Usage =
        """
        Usage: EccentricWare.Web3.RPC.FuzzTests <target> [input file or directory ...]
        Targets: unescaper, request
        Under libfuzzer-dotnet (scripts/fuzz.sh) the driver supplies the inputs. Otherwise each file is replayed
        once, and a property violation ends the process with an unhandled exception. A directory contributes its
        regular, non-hidden files (not dotfiles such as .gitkeep, not links). Replaying no file at all exits 1.
        """;

    // libfuzzer-dotnet sets this for the child process it starts; SharpFuzz reads it to attach the shared memory.
    private const string LibFuzzerSharedMemoryVariable = "__LIBFUZZER_SHM_ID";

    // SharpFuzz's trace bitmap size (Fuzzer.LibFuzzer MapSize).
    private const int TraceMapBytes = 1 << 16;

    public static int Main(string[] args)
    {
        ReadOnlySpanAction? target = args.Length == 0 ? null : args[0] switch
        {
            "unescaper" => UnescaperTarget.Run,
            "request" => RequestParserTarget.Run,
            _ => null,
        };

        if (target is null)
        {
            Console.Error.WriteLine(Usage);
            return 2;
        }

        // libfuzzer-dotnet passes one argument to the child (the target name), so replay cannot share SharpFuzz's own
        // fallback, which reads the input path from the first argument.
        if (Environment.GetEnvironmentVariable(LibFuzzerSharedMemoryVariable) is not null)
        {
            Fuzzer.LibFuzzer.Run(target);
            return 0;
        }

        return Replay(target, args.AsSpan(1));
    }

    private static unsafe int Replay(ReadOnlySpanAction target, ReadOnlySpan<string> paths)
    {
        if (paths.IsEmpty)
        {
            Console.Error.WriteLine(Usage);
            return 2;
        }

        // An instrumented library writes to the trace bitmap on every branch; give it memory when no driver does.
        SharpFuzz.Common.Trace.SharedMem = (byte*)NativeMemory.AllocZeroed(TraceMapBytes);
        int replayed = 0;
        foreach (string path in paths)
        {
            // scripts/replay-fuzz-seeds.sh counts a seed folder the same way, so its count check stays meaningful.
            string[] files = Directory.Exists(path)
                ? [.. new DirectoryInfo(path).EnumerateFiles()
                    .Where(f => !f.Name.StartsWith('.') && f.LinkTarget is null)
                    .Select(f => f.FullName)
                    .Order(StringComparer.Ordinal)]
                : [path];
            foreach (string file in files)
            {
                target(File.ReadAllBytes(file));
                replayed++;
            }
        }

        // Only directories without seed files get here (a missing path throws above). Passing them would report "no
        // property violation" while checking nothing, so an emptied seed corpus must fail the replay.
        if (replayed == 0)
        {
            Console.Error.WriteLine("Replayed 0 inputs: no directory given holds a seed file.");
            return 1;
        }

        Console.WriteLine($"Replayed {replayed} input(s) with no property violation.");
        return 0;
    }
}
