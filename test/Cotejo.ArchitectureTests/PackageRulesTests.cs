using System.Reflection;
using Cotejo.ArchitectureTests.Rules;

namespace Cotejo.ArchitectureTests;

/// <summary>ADR-0004 rules 2 and 3: packages allowed in Domain and Application.</summary>
public class PackageRulesTests
{
    public static TheoryData<string> InnerLayers => [LayerGraph.Domain, LayerGraph.Application];

    [Fact]
    public void Domain_csproj_has_no_package_reference() =>
        CsprojRules.ShouldHaveNoPackageReferences(RepositoryLayout.SourceCsproj(LayerGraph.Domain));

    [Fact]
    public void No_Directory_Build_or_Packages_file_injects_packages_into_Domain()
    {
        var files = PackageRules.PackageInjectingFilesFor(
            Path.GetDirectoryName(RepositoryLayout.SourceCsproj(LayerGraph.Domain))!,
            RepositoryLayout.RootDirectory);

        // Directory.Packages.props exists today; Directory.Build.* files are checked if they appear.
        files.Should().Contain(path => Path.GetFileName(path) == "Directory.Packages.props");

        foreach (var file in files)
        {
            CsprojRules.ShouldHaveNoPackageReferences(file);
        }
    }

    [Theory]
    [MemberData(nameof(InnerLayers))]
    public void Inner_layer_csproj_references_no_infrastructure_package(string project) =>
        CsprojRules.ShouldNotReferencePackages(
            RepositoryLayout.SourceCsproj(project),
            LayerGraph.InfrastructurePackages);

    [Theory]
    [MemberData(nameof(InnerLayers))]
    public void Inner_layer_restore_graph_has_no_infrastructure_package(string project)
    {
        var assets = Path.Combine(
            Path.GetDirectoryName(RepositoryLayout.SourceCsproj(project))!,
            "obj",
            "project.assets.json");

        File.Exists(assets).Should().BeTrue("restoring the architecture tests restores {0} too", project);

        PackageRules.ShouldNotRestorePackages(project, File.ReadAllText(assets), LayerGraph.InfrastructurePackages);
    }

    [Theory]
    [MemberData(nameof(InnerLayers))]
    public void Inner_layer_types_depend_on_no_infrastructure_assembly(string project) =>
        TypeDependencyRules.ShouldNotDependOnAssemblies(
            Assembly.Load(new AssemblyName(project)),
            LayerGraph.InfrastructurePackages);
}
