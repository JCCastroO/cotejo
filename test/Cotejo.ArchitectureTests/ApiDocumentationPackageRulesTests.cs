using System.Xml.Linq;

namespace Cotejo.ArchitectureTests;

/// <summary>
/// ADR-0009: the OpenAPI generator (<c>Microsoft.AspNetCore.OpenApi</c>) and the Swagger UI
/// (<c>Swashbuckle.*</c>) are referenced by <c>Cotejo.Api</c> alone.
/// </summary>
public class ApiDocumentationPackageRulesTests
{
    public static TheoryData<string> ProjectsOtherThanApi =>
        new(RepositoryLayout.SourceProjects.Keys
            .Concat(RepositoryLayout.TestProjects.Keys)
            .Where(name => !string.Equals(name, LayerGraph.Api, StringComparison.OrdinalIgnoreCase))
            .Order(StringComparer.Ordinal));

    [Fact]
    public void Api_references_the_OpenApi_and_SwaggerUI_packages()
    {
        var ids = DocumentationReferences(RepositoryLayout.SourceCsproj(LayerGraph.Api));

        ids.Should().Contain("Microsoft.AspNetCore.OpenApi");
        ids.Should().Contain("Swashbuckle.AspNetCore.SwaggerUI");
    }

    [Theory]
    [MemberData(nameof(ProjectsOtherThanApi))]
    public void No_other_project_references_OpenApi_or_Swashbuckle(string project)
    {
        var path = RepositoryLayout.SourceProjects.TryGetValue(project, out var source)
            ? source
            : RepositoryLayout.TestProjects[project];

        DocumentationReferences(path).Should().BeEmpty("only {0} may reference the API documentation packages", LayerGraph.Api);
    }

    private static List<string> DocumentationReferences(string csprojPath) =>
        XDocument.Load(csprojPath)
            .Descendants()
            .Where(element => element.Name.LocalName is "PackageReference" or "GlobalPackageReference")
            .Select(element => ((string?)element.Attribute("Include"))?.Trim() ?? string.Empty)
            .Where(id => id.Equals("Microsoft.AspNetCore.OpenApi", StringComparison.OrdinalIgnoreCase)
                || id.StartsWith("Swashbuckle.", StringComparison.OrdinalIgnoreCase))
            .ToList();
}
