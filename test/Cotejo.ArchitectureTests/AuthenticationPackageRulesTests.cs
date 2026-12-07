using System.Xml.Linq;

namespace Cotejo.ArchitectureTests;

/// <summary>
/// ADR-0011 sections 9 and 11: <c>Microsoft.AspNetCore.Authentication.*</c> (JwtBearer) is referenced by
/// <c>Cotejo.Api</c> alone.
/// </summary>
public class AuthenticationPackageRulesTests
{
    private const string AuthenticationPrefix = "Microsoft.AspNetCore.Authentication.";

    public static TheoryData<string> ProjectsOtherThanApi =>
        new(RepositoryLayout.SourceProjects.Keys
            .Concat(RepositoryLayout.TestProjects.Keys)
            .Where(name => !string.Equals(name, LayerGraph.Api, StringComparison.OrdinalIgnoreCase))
            .Order(StringComparer.Ordinal));

    [Fact]
    public void Api_references_the_JwtBearer_package() =>
        AuthenticationReferences(RepositoryLayout.SourceCsproj(LayerGraph.Api))
            .Should().Contain("Microsoft.AspNetCore.Authentication.JwtBearer");

    [Theory]
    [MemberData(nameof(ProjectsOtherThanApi))]
    public void No_other_project_references_an_authentication_package(string project)
    {
        var path = RepositoryLayout.SourceProjects.TryGetValue(project, out var source)
            ? source
            : RepositoryLayout.TestProjects[project];

        AuthenticationReferences(path).Should().BeEmpty("only {0} may reference {1}*", LayerGraph.Api, AuthenticationPrefix);
    }

    private static List<string> AuthenticationReferences(string csprojPath) =>
        XDocument.Load(csprojPath)
            .Descendants()
            .Where(element => element.Name.LocalName is "PackageReference" or "GlobalPackageReference")
            .Select(element => ((string?)element.Attribute("Include"))?.Trim() ?? string.Empty)
            .Where(id => id.StartsWith(AuthenticationPrefix, StringComparison.OrdinalIgnoreCase))
            .ToList();
}
