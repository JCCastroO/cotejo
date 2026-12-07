using System.Xml.Linq;

namespace Cotejo.ArchitectureTests;

/// <summary>
/// ADR-0011 section 11: <c>Aspire.Hosting.Keycloak</c> is referenced by the AppHost alone.
/// </summary>
public class KeycloakHostingPackageRulesTests
{
    private const string KeycloakHostingPackage = "Aspire.Hosting.Keycloak";

    public static TheoryData<string> ProjectsOtherThanAppHost =>
        new(RepositoryLayout.SourceProjects.Keys
            .Concat(RepositoryLayout.TestProjects.Keys)
            .Where(name => !string.Equals(name, LayerGraph.AppHost, StringComparison.OrdinalIgnoreCase))
            .Order(StringComparer.Ordinal));

    [Fact]
    public void AppHost_references_the_Keycloak_hosting_package() =>
        KeycloakReferences(RepositoryLayout.SourceCsproj(LayerGraph.AppHost)).Should().Contain(KeycloakHostingPackage);

    [Theory]
    [MemberData(nameof(ProjectsOtherThanAppHost))]
    public void No_other_project_references_the_Keycloak_hosting_package(string project)
    {
        var path = RepositoryLayout.SourceProjects.TryGetValue(project, out var source)
            ? source
            : RepositoryLayout.TestProjects[project];

        KeycloakReferences(path).Should().BeEmpty("only {0} may reference {1}", LayerGraph.AppHost, KeycloakHostingPackage);
    }

    private static List<string> KeycloakReferences(string csprojPath) =>
        XDocument.Load(csprojPath)
            .Descendants()
            .Where(element => element.Name.LocalName is "PackageReference" or "GlobalPackageReference")
            .Select(element => ((string?)element.Attribute("Include"))?.Trim() ?? string.Empty)
            .Where(id => id.Equals(KeycloakHostingPackage, StringComparison.OrdinalIgnoreCase))
            .ToList();
}
