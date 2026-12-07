using System.Reflection;
using Cotejo.ArchitectureTests.Rules;

namespace Cotejo.ArchitectureTests;

/// <summary>
/// Issue #26: the ADR-0006 module rules on the compiled Domain, Application and Data assemblies.
/// Every theory is driven by the module catalogue (<see cref="ModuleGraph.Modules"/>) and the
/// ADR-0006 matrix (<see cref="ModuleGraph.Matrix"/>), so a new module needs a catalogue entry and a
/// matrix row, not new test code.
/// </summary>
public class ModuleIsolationTests
{
    private const string Ledger = "Ledger";
    private const string Reconciliation = "Reconciliation";

    public static TheoryData<string, string> LayerModules
    {
        get
        {
            var data = new TheoryData<string, string>();
            foreach (var layer in ModuleGraph.LayerRoots)
            {
                foreach (var module in ModuleGraph.Modules.Where(module => ModuleGraph.LayerHasSlice(layer, module)))
                {
                    data.Add(layer, module);
                }
            }

            return data;
        }
    }

    public static TheoryData<string> Modules => new(ModuleGraph.Modules);

    public static TheoryData<string> Layers =>
        new(ModuleGraph.LayerRoots.Where(layer => !ModuleGraph.PartialLayers.ContainsKey(layer)));

    public static TheoryData<string> SharedKernelNamespaces => new(ModuleGraph.SharedKernelNamespaces);

    [Fact]
    public void Catalogue_lists_the_eight_modules_of_spec_0001() =>
        ModuleGraph.Modules.Should().BeEquivalentTo(
            ["Tenancy", "Contracts", "Ingestion", "Ledger", "Reconciliation", "Closing", "Insights", "Audit"],
            "the module rules must run on the real catalogue, not pass on an empty set");

    [Fact]
    public void Matrix_has_exactly_one_row_per_catalogue_module() =>
        ModuleGraph.Matrix.Keys.Should().BeEquivalentTo(
            ModuleGraph.Modules,
            "a new module needs its ADR-0006 matrix row (consumer <- producers) in ModuleGraph.Matrix");

    [Theory]
    [MemberData(nameof(Modules))]
    public void Matrix_row_names_only_other_catalogue_modules(string module) =>
        ModuleGraph.Matrix[module].Should().OnlyContain(
            producer => producer != module && ModuleGraph.Modules.Contains(producer),
            "a module never handles its own integration events (ADR-0008) and producers must be modules");

    [Fact]
    public void Matrix_is_acyclic()
    {
        var cycle = ModuleBoundaries.FindCycle(ModuleGraph.Matrix);

        cycle.Should().BeEmpty("ADR-0006 section 4 requires an acyclic matrix, but found {0}", string.Join(" <- ", cycle));
    }

    [Theory]
    [MemberData(nameof(LayerModules))]
    public void Module_references_other_modules_only_through_matrix_integration_events(string layer, string module) =>
        TypeDependencyRules.ShouldNotDependOnNamespaces(
            Load(layer),
            $"{layer}.{module}",
            ModuleGraph.Boundaries.ForbiddenFor(module, allowMatrixIntegrationEvents: true),
            $"ADR-0006 sections 4 and 5, module {module}");

    [Theory]
    [MemberData(nameof(Modules))]
    public void Data_module_depends_only_on_its_own_Domain_and_Application_slices_and_the_shared_kernel(string module) =>
        TypeDependencyRules.ShouldNotDependOnNamespaces(
            Load(LayerGraph.Data),
            $"{LayerGraph.Data}.{module}",
            ModuleGraph.Boundaries.ForbiddenFor(module, allowMatrixIntegrationEvents: false),
            $"ADR-0006 section 7, Data slice of module {module}");

    [Theory]
    [MemberData(nameof(Layers))]
    public void No_Ledger_type_references_any_Reconciliation_namespace(string layer)
    {
        ModuleGraph.Modules.Should().Contain([Ledger, Reconciliation]);

        TypeDependencyRules.ShouldNotDependOnNamespaces(
            Load(layer),
            $"{layer}.{Ledger}",
            ModuleGraph.Boundaries.NamespacesOf(Reconciliation),
            "ADR-0006 section 4: Ledger has no reference of any kind to Reconciliation, IntegrationEvents included");
    }

    [Fact]
    public void Reconciliation_namespaces_include_its_IntegrationEvents() =>
        ModuleGraph.Boundaries.NamespacesOf(Reconciliation)
            .Forbids("Cotejo.Application.Reconciliation.IntegrationEvents").Should().BeTrue();

    [Theory]
    [MemberData(nameof(SharedKernelNamespaces))]
    public void Shared_kernel_references_no_module_namespace(string sharedKernelNamespace) =>
        TypeDependencyRules.ShouldNotDependOnNamespaces(
            Load(sharedKernelNamespace[..sharedKernelNamespace.LastIndexOf('.')]),
            sharedKernelNamespace,
            ModuleGraph.Boundaries.AllModuleNamespaces(),
            "ADR-0006 section 2: the shared kernel references no module namespace",
            // Cotejo.Application.Abstractions has no type yet (ADR-0008 adds them); an empty
            // namespace passes. That the rule fails on a violation is proven by ViolationProofTests.
            requireTypes: false);

    [Fact]
    public void Data_seeding_seam_references_no_module_namespace_and_no_seeder() =>
        TypeDependencyRules.ShouldNotDependOnNamespaces(
            Load(LayerGraph.Data),
            $"{LayerGraph.Data}.Seeding",
            new NamespaceSet([.. ModuleGraph.Boundaries.AllModuleNamespaces().Forbidden, $"{LayerGraph.Data}.Messaging"]),
            "ADR-0008 section 9 (task #56): the seeder seam and runner know no module and no concrete seeder");

    [Fact]
    public void Notification_handlers_handle_only_domain_events_of_their_own_module() =>
        NotificationHandlerRules.ShouldHandleOnlyOwnModuleDomainEvents(
            Load(LayerGraph.Application),
            ModuleGraph.Boundaries);

    private static Assembly Load(string project) => Assembly.Load(new AssemblyName(project));
}
