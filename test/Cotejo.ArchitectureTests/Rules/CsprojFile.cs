using System.Xml.Linq;

namespace Cotejo.ArchitectureTests.Rules;

/// <summary>
/// The parts of a <c>.csproj</c> (or any MSBuild file) the architecture rules need, read with
/// <see cref="System.Xml.Linq"/>. The csproj is the source of truth for the reference graph: the
/// compiler drops an assembly reference that no code uses (ADR-0007).
/// </summary>
public sealed record CsprojFile(
    string ProjectName,
    IReadOnlyList<string> ProjectReferences,
    IReadOnlyList<string> PackageReferences)
{
    public static CsprojFile Load(string path)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);

        return Parse(Path.GetFileNameWithoutExtension(path), File.ReadAllText(path));
    }

    /// <param name="projectName">Name used in failure messages, e.g. <c>Cotejo.Domain</c>.</param>
    /// <param name="xml">Content of the MSBuild file.</param>
    public static CsprojFile Parse(string projectName, string xml)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(projectName);
        ArgumentNullException.ThrowIfNull(xml);

        var document = XDocument.Parse(xml);

        return new CsprojFile(
            projectName,
            [.. Includes(document, "ProjectReference").Select(ProjectNameFromPath)],
            [.. Includes(document, "PackageReference", "GlobalPackageReference")]);
    }

    private static IEnumerable<string> Includes(XDocument document, params string[] itemNames) =>
        document.Descendants()
            .Where(element => itemNames.Contains(element.Name.LocalName))
            .Select(element => (string?)element.Attribute("Include"))
            .Where(include => !string.IsNullOrWhiteSpace(include))
            .Select(include => include!.Trim());

    // Include paths use '\' in this repo; normalise so the name is found on any OS.
    private static string ProjectNameFromPath(string include) =>
        Path.GetFileNameWithoutExtension(include.Replace('\\', '/').Split('/')[^1]);
}
