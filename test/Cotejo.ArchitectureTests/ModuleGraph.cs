using Cotejo.Application;
using Cotejo.Application.Modules;
using Cotejo.ArchitectureTests.Rules;
using Microsoft.Extensions.DependencyInjection;

namespace Cotejo.ArchitectureTests;

/// <summary>
/// The ADR-0006 module layout for the real assemblies: the modules come from the module catalogue
/// (issue #25, the <see cref="ModuleDescriptor"/> entries <c>AddApplication()</c> registers), the
/// matrix is ADR-0006 section 4. A new module is a catalogue entry plus a matrix row here.
/// </summary>
public static class ModuleGraph
{
    /// <summary>The layers holding module slices (ADR-0006 section 1).</summary>
    public static readonly string[] LayerRoots =
        [LayerGraph.Domain, LayerGraph.Application, LayerGraph.Data, LayerGraph.Identity];

    /// <summary>
    /// Layers that hold only some module slices: <c>Cotejo.Identity</c> has only <c>Tenancy</c> (ADR-0013 section 1).
    /// Every other layer root has a slice for every module.
    /// </summary>
    public static readonly IReadOnlyDictionary<string, string[]> PartialLayers = new Dictionary<string, string[]>
    {
        [LayerGraph.Identity] = ["Tenancy"],
    };

    /// <summary>True when <paramref name="layer"/> is expected to hold a slice of <paramref name="module"/>.</summary>
    public static bool LayerHasSlice(string layer, string module) =>
        !PartialLayers.TryGetValue(layer, out var modules) || modules.Contains(module);

    /// <summary>ADR-0006 section 2.</summary>
    public static readonly string[] SharedKernelNamespaces =
        ["Cotejo.Domain.Results", "Cotejo.Domain.Abstractions", "Cotejo.Application.Abstractions"];

    /// <summary>
    /// ADR-0006 section 4: consumer to the producers whose integration events it may handle. Any edge
    /// not listed is forbidden; adding one requires amending ADR-0006.
    /// </summary>
    public static readonly IReadOnlyDictionary<string, string[]> Matrix = new Dictionary<string, string[]>
    {
        ["Tenancy"] = [],
        ["Contracts"] = ["Tenancy"],
        ["Ingestion"] = ["Tenancy"],
        ["Ledger"] = ["Tenancy", "Ingestion"],
        ["Reconciliation"] = ["Tenancy", "Contracts", "Ledger"],
        ["Closing"] = ["Tenancy", "Ledger", "Reconciliation"],
        ["Insights"] = ["Tenancy", "Contracts", "Ingestion", "Ledger", "Reconciliation", "Closing"],
        ["Audit"] = ["Tenancy", "Contracts", "Ingestion", "Ledger", "Reconciliation", "Closing", "Insights"],
    };

    private static readonly Lazy<string[]> CatalogueModules = new(ReadCatalogue);

    /// <summary>The module names in the module catalogue, in registration order.</summary>
    public static IReadOnlyList<string> Modules => CatalogueModules.Value;

    public static ModuleBoundaries Boundaries => new(Modules, Matrix, LayerRoots, LayerGraph.Application);

    private static string[] ReadCatalogue()
    {
        var services = new ServiceCollection();
        services.AddApplication();

        using var provider = services.BuildServiceProvider();

        return [.. provider.GetRequiredService<IEnumerable<ModuleDescriptor>>().Select(module => module.Name)];
    }
}
