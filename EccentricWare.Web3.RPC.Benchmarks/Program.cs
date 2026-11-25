using BenchmarkDotNet.Configs;
using BenchmarkDotNet.Running;

// Write reports under the repository's git-ignored artifacts/ folder instead of
// BenchmarkDotNet.Artifacts/ in the working directory. --artifacts on the command line still wins.
IConfig config = DefaultConfig.Instance.WithArtifactsPath(Path.Combine(FindRepoRoot(), "artifacts", "benchmarks"));
BenchmarkSwitcher.FromAssembly(typeof(Program).Assembly).Run(args, config);

// The repository root holds the .slnx; fall back to the working directory outside the repository.
static string FindRepoRoot()
{
    for (DirectoryInfo? dir = new(AppContext.BaseDirectory); dir is not null; dir = dir.Parent)
    {
        if (File.Exists(Path.Combine(dir.FullName, "EccentricWare.Web3.RPC.slnx")))
        {
            return dir.FullName;
        }
    }

    return Environment.CurrentDirectory;
}
