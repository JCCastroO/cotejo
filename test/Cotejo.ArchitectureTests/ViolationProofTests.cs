using Cotejo.ArchitectureTests.Fixtures;
using Cotejo.ArchitectureTests.Fixtures.ForbiddenDataUsage;
using Cotejo.ArchitectureTests.Fixtures.ForbiddenVersion7Call;
using Cotejo.ArchitectureTests.Rules;
using Cotejo.Domain.Abstractions;

namespace Cotejo.ArchitectureTests;

/// <summary>
/// Runs the same rule helpers the layer tests use against fixtures with deliberate violations, so
/// a rule that can never fail is caught.
/// </summary>
public class ViolationProofTests
{
    private const string FixtureNamespace = "Cotejo.ArchitectureTests.Fixtures.ForbiddenDataUsage";
    private const string Version7FixtureNamespace = "Cotejo.ArchitectureTests.Fixtures.ForbiddenVersion7Call";

    [Fact]
    public void Project_reference_rule_fails_on_a_Domain_csproj_referencing_Data()
    {
        var domain = CsprojFile.Parse(LayerGraph.Domain, CsprojFixtures.DomainReferencingData);

        var act = () => CsprojRules.ShouldNotReferenceProjects(
            domain,
            LayerGraph.ForbiddenProjectsFor(LayerGraph.Domain));

        act.Should().Throw<Exception>()
            .Which.Message.Should().Contain("Cotejo.Domain").And.Contain("references [Cotejo.Data]");
    }

    [Fact]
    public void Project_reference_rule_passes_when_the_reference_is_allowed()
    {
        var application = CsprojFile.Parse(LayerGraph.Application, CsprojFixtures.ApplicationReferencingEfCore);

        var act = () => CsprojRules.ShouldNotReferenceProjects(
            application,
            LayerGraph.ForbiddenProjectsFor(LayerGraph.Application, LayerGraph.Domain));

        act.Should().NotThrow();
    }

    [Fact]
    public void Package_rule_fails_on_an_Application_csproj_referencing_EF_Core()
    {
        var application = CsprojFile.Parse(LayerGraph.Application, CsprojFixtures.ApplicationReferencingEfCore);

        var act = () => CsprojRules.ShouldNotReferencePackages(application, LayerGraph.InfrastructurePackages);

        act.Should().Throw<Exception>()
            .Which.Message.Should().Contain("Cotejo.Application")
            .And.Contain("references [Microsoft.EntityFrameworkCore.Relational]")
            .And.NotContain("references [Mediator.Abstractions");
    }

    [Fact]
    public void No_package_rule_fails_on_a_Domain_csproj_with_any_package()
    {
        var domain = CsprojFile.Parse(LayerGraph.Domain, CsprojFixtures.ApplicationReferencingEfCore);

        var act = () => CsprojRules.ShouldHaveNoPackageReferences(domain);

        act.Should().Throw<Exception>()
            .Which.Message.Should().Contain("Cotejo.Domain")
            .And.Contain("Mediator.Abstractions, Microsoft.EntityFrameworkCore.Relational");
    }

    [Fact]
    public void No_package_rule_fails_on_a_Directory_Build_props_injecting_a_package()
    {
        var props = CsprojFile.Parse("Directory.Build.props", CsprojFixtures.DirectoryBuildPropsInjectingPackage);

        var act = () => CsprojRules.ShouldHaveNoPackageReferences(props);

        act.Should().Throw<Exception>()
            .Which.Message.Should().Contain("Directory.Build.props").And.Contain("[Npgsql]");
    }

    [Fact]
    public void No_package_rule_fails_on_a_Directory_Packages_props_with_a_global_package()
    {
        var props = CsprojFile.Parse(
            "Directory.Packages.props",
            CsprojFixtures.DirectoryPackagesPropsWithGlobalPackage);

        var act = () => CsprojRules.ShouldHaveNoPackageReferences(props);

        act.Should().Throw<Exception>()
            .Which.Message.Should().Contain("Directory.Packages.props").And.Contain("[StackExchange.Redis]");
    }

    [Fact]
    public void Restore_graph_rule_fails_on_a_transitive_infrastructure_package()
    {
        var act = () => PackageRules.ShouldNotRestorePackages(
            LayerGraph.Application,
            CsprojFixtures.RestoreGraphWithTransitiveNpgsql,
            LayerGraph.InfrastructurePackages);

        act.Should().Throw<Exception>()
            .Which.Message.Should().Contain("Cotejo.Application").And.Contain("contains [Npgsql]");
    }

    [Fact]
    public void Type_rule_fails_on_a_type_using_CotejoDbContext()
    {
        var act = () => TypeDependencyRules.ShouldNotDependOnAssemblies(
            typeof(DomainTypeUsingDbContext).Assembly,
            LayerGraph.ForbiddenProjectsFor(LayerGraph.Domain),
            FixtureNamespace);

        act.Should().Throw<Exception>()
            .Which.Message.Should().Contain(typeof(DomainTypeUsingDbContext).FullName)
            .And.Contain("Cotejo.Data.CotejoDbContext (Cotejo.Data)");
    }

    [Fact]
    public void Type_rule_passes_on_the_fixture_when_Data_is_allowed()
    {
        var act = () => TypeDependencyRules.ShouldNotDependOnAssemblies(
            typeof(DomainTypeUsingDbContext).Assembly,
            LayerGraph.ForbiddenProjectsFor(LayerGraph.Domain, LayerGraph.Data),
            FixtureNamespace);

        act.Should().NotThrow();
    }

    [Fact]
    public void Call_rule_fails_on_a_type_calling_Guid_CreateVersion7()
    {
        var act = () => TypeDependencyRules.ShouldCallOnlyFrom(
            typeof(TypeCallingCreateVersion7).Assembly,
            typeof(Guid),
            nameof(Guid.CreateVersion7),
            typeof(EntityId),
            Version7FixtureNamespace);

        act.Should().Throw<Exception>()
            .Which.Message.Should().Contain(typeof(TypeCallingCreateVersion7).FullName)
            .And.Contain("System.Guid::CreateVersion7()")
            .And.Contain("System.Guid::CreateVersion7(System.DateTimeOffset)");
    }

    [Fact]
    public void Call_rule_passes_on_the_fixture_when_it_is_the_allowed_caller()
    {
        var act = () => TypeDependencyRules.ShouldCallOnlyFrom(
            typeof(TypeCallingCreateVersion7).Assembly,
            typeof(Guid),
            nameof(Guid.CreateVersion7),
            typeof(TypeCallingCreateVersion7),
            Version7FixtureNamespace);

        act.Should().NotThrow();
    }
}
