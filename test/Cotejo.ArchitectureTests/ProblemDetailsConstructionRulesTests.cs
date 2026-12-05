using System.Text.RegularExpressions;

namespace Cotejo.ArchitectureTests;

/// <summary>
/// ADR-0002 / ADR-0010 section 9: ProblemDetails are built only in <c>Cotejo.Api.Http</c> (the Result mapper
/// and the exception handler); endpoints never build them by hand.
/// </summary>
public partial class ProblemDetailsConstructionRulesTests
{
    [Fact]
    public void No_source_file_outside_Api_Http_builds_a_ProblemDetails()
    {
        var offenders = SourceFilesOutsideApiHttp()
            .Where(path => Construction().IsMatch(File.ReadAllText(path)))
            .Select(path => Path.GetRelativePath(RepositoryLayout.RootDirectory, path))
            .ToList();

        offenders.Should().BeEmpty("ProblemDetails are built only in src/Cotejo.Api/Http");
    }

    [Fact]
    public void Api_Http_does_build_ProblemDetails_so_the_rule_scans_something()
    {
        var http = Path.Combine(RepositoryLayout.RootDirectory, "src", "Cotejo.Api", "Http");

        Directory.EnumerateFiles(http, "*.cs").Any(p => Construction().IsMatch(File.ReadAllText(p))).Should().BeTrue();
    }

    private static IEnumerable<string> SourceFilesOutsideApiHttp()
    {
        var src = Path.Combine(RepositoryLayout.RootDirectory, "src");
        var http = Path.Combine(src, "Cotejo.Api", "Http") + Path.DirectorySeparatorChar;

        return Directory.EnumerateFiles(src, "*.cs", SearchOption.AllDirectories)
            .Where(p => !p.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}")
                && !p.Contains($"{Path.DirectorySeparatorChar}bin{Path.DirectorySeparatorChar}")
                && !p.StartsWith(http, StringComparison.OrdinalIgnoreCase));
    }

    [GeneratedRegex(@"new\s+(Http)?(Validation)?ProblemDetails\s*[\({]|(Typed)?Results\.(Validation)?Problem\s*\(|\.ProblemDetails\s*=")]
    private static partial Regex Construction();
}
