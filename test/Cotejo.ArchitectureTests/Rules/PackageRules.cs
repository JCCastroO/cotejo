using System.Text.Json;

namespace Cotejo.ArchitectureTests.Rules;

/// <summary>
/// Package rules that need more than one csproj: MSBuild files that inject packages into every
/// project below them, and the restored package graph (direct and transitive).
/// </summary>
public static class PackageRules
{
    /// <summary>
    /// The <c>Directory.Build.props</c>/<c>.targets</c> files MSBuild imports for a project, from
    /// its directory up to the repository root, plus <c>Directory.Packages.props</c> (whose
    /// <c>GlobalPackageReference</c> items reach every project).
    /// </summary>
    public static IReadOnlyList<string> PackageInjectingFilesFor(string projectDirectory, string repositoryRoot)
    {
        var root = Path.GetFullPath(repositoryRoot).TrimEnd(Path.DirectorySeparatorChar);
        var files = new List<string>();

        for (var directory = new DirectoryInfo(projectDirectory); directory is not null; directory = directory.Parent)
        {
            files.AddRange(
                new[] { "Directory.Build.props", "Directory.Build.targets", "Directory.Packages.props" }
                    .Select(name => Path.Combine(directory.FullName, name))
                    .Where(File.Exists));

            var current = directory.FullName.TrimEnd(Path.DirectorySeparatorChar);

            if (string.Equals(current, root, StringComparison.OrdinalIgnoreCase))
            {
                break;
            }
        }

        return files;
    }

    /// <summary>
    /// Fails when the restore output (<c>obj/project.assets.json</c>) of a project contains a
    /// package matching <paramref name="forbidden"/>, directly or transitively.
    /// </summary>
    public static void ShouldNotRestorePackages(string projectName, string assetsJson, NamePatterns forbidden)
    {
        ArgumentNullException.ThrowIfNull(assetsJson);
        ArgumentNullException.ThrowIfNull(forbidden);

        using var document = JsonDocument.Parse(assetsJson);

        var offending = document.RootElement.GetProperty("libraries").EnumerateObject()
            .Where(library => library.Value.GetProperty("type").GetString() == "package")
            .Select(library => library.Name.Split('/')[0])
            .Where(forbidden.Matches)
            .Order(StringComparer.Ordinal)
            .ToList();

        offending.Should().BeEmpty(
            "ADR-0004 rule 3 forbids {0} to depend on any of [{1}], even transitively, "
            + "but its restore graph contains [{2}]",
            projectName,
            forbidden,
            string.Join(", ", offending));
    }
}
