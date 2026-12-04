using System.Xml.Linq;

namespace Cotejo.ArchitectureTests;

/// <summary>
/// ADR-0008 section 9 (task #28): <c>Microsoft.EntityFrameworkCore.Design</c> is design-time only. It is
/// referenced by <c>Cotejo.Data</c> alone, with <c>PrivateAssets="all"</c>, so it never flows to the
/// Api or to test projects.
/// </summary>
public class DesignPackageRulesTests
{
    private const string DesignPackage = "Microsoft.EntityFrameworkCore.Design";

    public static TheoryData<string> ProjectsOtherThanData =>
        new(RepositoryLayout.SourceProjects.Keys
            .Concat(RepositoryLayout.TestProjects.Keys)
            .Where(name => !string.Equals(name, LayerGraph.Data, StringComparison.OrdinalIgnoreCase))
            .Order(StringComparer.Ordinal));

    [Fact]
    public void Data_references_the_Design_package_with_PrivateAssets_all()
    {
        var references = DesignReferences(RepositoryLayout.SourceCsproj(LayerGraph.Data));

        var reference = references.Should().ContainSingle(
            "{0} must reference {1} for dotnet ef", LayerGraph.Data, DesignPackage).Subject;
        PrivateAssets(reference).Should().Be("all", "{0} must not flow to projects that reference {1}", DesignPackage, LayerGraph.Data);
    }

    [Theory]
    [MemberData(nameof(ProjectsOtherThanData))]
    public void No_other_project_references_the_Design_package(string project)
    {
        var path = RepositoryLayout.SourceProjects.TryGetValue(project, out var source)
            ? source
            : RepositoryLayout.TestProjects[project];

        DesignReferences(path).Should().BeEmpty("only {0} may reference {1}", LayerGraph.Data, DesignPackage);
    }

    private static List<XElement> DesignReferences(string csprojPath) =>
        XDocument.Load(csprojPath)
            .Descendants()
            .Where(element => element.Name.LocalName is "PackageReference" or "GlobalPackageReference")
            .Where(element => string.Equals(
                ((string?)element.Attribute("Include"))?.Trim(), DesignPackage, StringComparison.OrdinalIgnoreCase))
            .ToList();

    // PrivateAssets may be an attribute or a child element.
    private static string? PrivateAssets(XElement reference) =>
        ((string?)reference.Attribute("PrivateAssets")
            ?? reference.Elements().FirstOrDefault(child => child.Name.LocalName == "PrivateAssets")?.Value)
        ?.Trim();
}
