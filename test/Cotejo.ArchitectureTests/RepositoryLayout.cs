namespace Cotejo.ArchitectureTests;

/// <summary>
/// Locates the repository from the test assembly and lists its projects, so the csproj rules read
/// the real files (ADR-0007: walk up to <c>Cotejo.slnx</c>).
/// </summary>
public static class RepositoryLayout
{
    private const string SolutionFileName = "Cotejo.slnx";

    private static readonly Lazy<string> Root = new(FindRoot);

    public static string RootDirectory => Root.Value;

    /// <summary>Every <c>src/*/*.csproj</c>, keyed by project name.</summary>
    public static IReadOnlyDictionary<string, string> SourceProjects => Projects("src");

    /// <summary>Every <c>test/*/*.csproj</c>, keyed by project name.</summary>
    public static IReadOnlyDictionary<string, string> TestProjects => Projects("test");

    public static string SourceCsproj(string projectName) =>
        SourceProjects.TryGetValue(projectName, out var path)
            ? path
            : throw new InvalidOperationException(
                $"Project {projectName} was not found under src/ in {RootDirectory}.");

    private static Dictionary<string, string> Projects(string folder) =>
        Directory.EnumerateDirectories(Path.Combine(RootDirectory, folder))
            .SelectMany(directory => Directory.EnumerateFiles(directory, "*.csproj"))
            .ToDictionary(path => Path.GetFileNameWithoutExtension(path), StringComparer.OrdinalIgnoreCase);

    private static string FindRoot()
    {
        var start = Path.GetDirectoryName(typeof(RepositoryLayout).Assembly.Location)!;

        for (var directory = new DirectoryInfo(start); directory is not null; directory = directory.Parent)
        {
            if (File.Exists(Path.Combine(directory.FullName, SolutionFileName)))
            {
                return directory.FullName;
            }
        }

        throw new InvalidOperationException($"{SolutionFileName} was not found above {start}.");
    }
}
