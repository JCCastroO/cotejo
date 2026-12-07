using System.Reflection;
using Cotejo.ArchitectureTests.Rules;

namespace Cotejo.ArchitectureTests;

/// <summary>
/// One pair of tests per ADR-0004 row (with the ADR-0006 amendment): the csproj
/// <c>ProjectReference</c> items, and the type-level dependencies of the compiled assembly. Both are
/// needed: the compiler drops an unused <c>ProjectReference</c>, so the assembly alone misses it.
/// </summary>
public class LayerGraphTests
{
    public static TheoryData<string> InfrastructureProjects =>
        [LayerGraph.Data, LayerGraph.Cache, LayerGraph.Transport, LayerGraph.Identity];

    [Fact]
    public void Repository_layout_finds_every_source_project()
    {
        RepositoryLayout.SourceProjects.Keys.Should().BeEquivalentTo(
            [
                LayerGraph.Domain,
                LayerGraph.Application,
                LayerGraph.Data,
                LayerGraph.Cache,
                LayerGraph.Transport,
                LayerGraph.Identity,
                LayerGraph.ServiceDefaults,
                LayerGraph.Api,
                LayerGraph.AppHost,
            ],
            "the csproj rules must read the real src/ projects, not pass on an empty set");
    }

    [Fact]
    public void Domain_csproj_references_no_Cotejo_project() =>
        CsprojRules.ShouldNotReferenceProjects(
            RepositoryLayout.SourceCsproj(LayerGraph.Domain),
            LayerGraph.ForbiddenProjectsFor(LayerGraph.Domain));

    [Fact]
    public void Domain_types_depend_on_no_Cotejo_assembly() =>
        TypeDependencyRules.ShouldNotDependOnAssemblies(
            Load(LayerGraph.Domain),
            LayerGraph.ForbiddenProjectsFor(LayerGraph.Domain));

    [Fact]
    public void Application_csproj_references_only_Domain() =>
        CsprojRules.ShouldNotReferenceProjects(
            RepositoryLayout.SourceCsproj(LayerGraph.Application),
            LayerGraph.ForbiddenProjectsFor(LayerGraph.Application, LayerGraph.Domain));

    [Fact]
    public void Application_types_depend_only_on_Domain() =>
        TypeDependencyRules.ShouldNotDependOnAssemblies(
            Load(LayerGraph.Application),
            LayerGraph.ForbiddenProjectsFor(LayerGraph.Application, LayerGraph.Domain));

    [Theory]
    [MemberData(nameof(InfrastructureProjects))]
    public void Infrastructure_csproj_references_only_Domain_and_Application(string project) =>
        CsprojRules.ShouldNotReferenceProjects(
            RepositoryLayout.SourceCsproj(project),
            LayerGraph.ForbiddenProjectsFor(project, LayerGraph.Domain, LayerGraph.Application));

    [Theory]
    [MemberData(nameof(InfrastructureProjects))]
    public void Infrastructure_types_depend_only_on_Domain_and_Application(string project) =>
        TypeDependencyRules.ShouldNotDependOnAssemblies(
            Load(project),
            LayerGraph.ForbiddenProjectsFor(project, LayerGraph.Domain, LayerGraph.Application));

    [Fact]
    public void ServiceDefaults_csproj_references_no_Cotejo_project() =>
        CsprojRules.ShouldNotReferenceProjects(
            RepositoryLayout.SourceCsproj(LayerGraph.ServiceDefaults),
            LayerGraph.ForbiddenProjectsFor(LayerGraph.ServiceDefaults));

    [Fact]
    public void ServiceDefaults_types_depend_on_no_Cotejo_assembly() =>
        TypeDependencyRules.ShouldNotDependOnAssemblies(
            Load(LayerGraph.ServiceDefaults),
            LayerGraph.ForbiddenProjectsFor(LayerGraph.ServiceDefaults));

    [Fact]
    public void Api_csproj_references_only_ServiceDefaults_Data_Cache_Transport_Identity_and_Application() =>
        CsprojRules.ShouldNotReferenceProjects(
            RepositoryLayout.SourceCsproj(LayerGraph.Api),
            LayerGraph.ForbiddenProjectsFor(
                LayerGraph.Api,
                LayerGraph.ServiceDefaults,
                LayerGraph.Data,
                LayerGraph.Cache,
                LayerGraph.Transport,
                LayerGraph.Identity,
                LayerGraph.Application));

    [Fact]
    public void AppHost_csproj_references_only_Api() =>
        CsprojRules.ShouldNotReferenceProjects(
            RepositoryLayout.SourceCsproj(LayerGraph.AppHost),
            LayerGraph.ForbiddenProjectsFor(LayerGraph.AppHost, LayerGraph.Api));

    private static Assembly Load(string project) => Assembly.Load(new AssemblyName(project));
}
