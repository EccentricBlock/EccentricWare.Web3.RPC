using System.Reflection;
using System.Runtime.CompilerServices;

namespace EccentricWare.Web3.RPC.Tests;

// Assembly-level checks: identity, version, InternalsVisibleTo, trimming metadata and forbidden references.
// The tests load the library by name, so they check the assembly the test run resolves.
[TestClass]
public sealed class LibraryAssemblyTests
{
    private const string LibraryName = "EccentricWare.Web3.RPC";

    private static Assembly LoadLibrary() => Assembly.Load(new AssemblyName(LibraryName));

    [TestMethod]
    public void LibraryAssembly_Loads_FromTestOutput()
    {
        Assembly library = LoadLibrary();

        Assert.AreEqual(LibraryName, library.GetName().Name);
    }

    [TestMethod]
    public void LibraryAssembly_Version_Is100()
    {
        Assembly library = LoadLibrary();

        // The version comes from <Version> in Directory.Build.props, and release.yml requires the v* tag to equal it.
        Assert.AreEqual(new Version(1, 0, 0, 0), library.GetName().Version);
        string? informational = library.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion;
        Assert.IsNotNull(informational);
        // SourceLink appends "+<commit>"; the SemVer part must be exactly 1.0.0.
        Assert.AreEqual("1.0.0", informational.Split('+')[0]);
    }

    [TestMethod]
    public void LibraryAssembly_GrantsInternalsVisibleTo_TestFuzzAndBenchmarkAssembliesOnly()
    {
        Assembly library = LoadLibrary();
        string testAssemblyName = typeof(LibraryAssemblyTests).Assembly.GetName().Name!;

        string[] grantees = library.GetCustomAttributes<InternalsVisibleToAttribute>()
            .Select(attribute => attribute.AssemblyName)
            .Order(StringComparer.Ordinal)
            .ToArray();

        // The fuzz harness (spec §17.5) must call JsonUnescaper inside this assembly, because scripts/fuzz.sh instruments
        // this DLL; a linked copy of the source would fuzz uninstrumented or duplicated code. The benchmarks measure the
        // internal tokeniser and pools. No grantee is packed.
        string[] expected = [.. new[] { testAssemblyName, "EccentricWare.Web3.RPC.FuzzTests", "EccentricWare.Web3.RPC.Benchmarks" }.Order(StringComparer.Ordinal)];
        CollectionAssert.AreEqual(expected, grantees, "Only the test, fuzz and benchmark assemblies may see internals.");
    }

    [TestMethod]
    public void LibraryAssembly_IsMarkedTrimmable()
    {
        // IsAotCompatible implies IsTrimmable, which the SDK records as assembly metadata.
        Assembly library = LoadLibrary();

        string? trimmable = library.GetCustomAttributes<AssemblyMetadataAttribute>()
            .SingleOrDefault(attribute => attribute.Key == "IsTrimmable")?.Value;

        Assert.AreEqual("True", trimmable);
    }

    [TestMethod]
    [DataRow("Microsoft.EntityFrameworkCore")]
    [DataRow("Microsoft.Extensions.")]
    [DataRow("Microsoft.AspNetCore")]
    public void LibraryAssembly_DoesNotReference_ForbiddenDependency(string forbiddenPrefix)
    {
        // Spec G6, direct references only. Transitive package dependencies are checked
        // against the packed .nuspec and a consumer deps.json by scripts/check-dependencies.sh.
        Assembly library = LoadLibrary();

        string[] offenders = library.GetReferencedAssemblies()
            .Select(reference => reference.Name ?? string.Empty)
            .Where(name => name.StartsWith(forbiddenPrefix, StringComparison.Ordinal))
            .ToArray();

        Assert.IsEmpty(offenders, string.Join(", ", offenders));
    }
}
