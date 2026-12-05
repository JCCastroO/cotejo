namespace Cotejo.ArchitectureTests.Rules;

/// <summary>
/// The ADR-0006 module rules as namespace sets, parameterised by the modules, the matrix and the
/// layer root namespaces, so the same rules run against the real assemblies and against fixtures.
/// </summary>
/// <param name="modules">Module names, e.g. <c>Ledger</c>.</param>
/// <param name="matrix">Consumer module to the producer modules whose integration events it may handle.</param>
/// <param name="layerRoots">Root namespace of each layer holding module slices, e.g. <c>Cotejo.Domain</c>.</param>
/// <param name="integrationEventsRoot">Layer root of <c>&lt;Module&gt;.IntegrationEvents</c>, e.g. <c>Cotejo.Application</c>.</param>
public sealed class ModuleBoundaries(
    IEnumerable<string> modules,
    IReadOnlyDictionary<string, string[]> matrix,
    IEnumerable<string> layerRoots,
    string integrationEventsRoot)
{
    public const string IntegrationEventsNamespace = "IntegrationEvents";

    private readonly string[] _modules = [.. modules];
    private readonly string[] _layerRoots = [.. layerRoots];

    public IReadOnlyList<string> Modules => _modules;

    /// <summary>The producers <paramref name="consumer"/> may handle; none when it has no matrix row.</summary>
    public IReadOnlyList<string> ProducersFor(string consumer) =>
        matrix.TryGetValue(consumer, out var producers) ? producers : [];

    /// <summary>Every namespace of <paramref name="module"/>, in every layer, with no exception.</summary>
    public NamespaceSet NamespacesOf(string module) => new(RootsOf(module));

    /// <summary>Every namespace of every module, with no exception (what the shared kernel may not use).</summary>
    public NamespaceSet AllModuleNamespaces() => new(_modules.SelectMany(RootsOf));

    /// <summary>
    /// What a type of <paramref name="module"/> may not use: every namespace of every other module,
    /// except, when <paramref name="allowMatrixIntegrationEvents"/> is set, the
    /// <c>IntegrationEvents</c> namespace of each producer in the module's matrix row.
    /// </summary>
    public NamespaceSet ForbiddenFor(string module, bool allowMatrixIntegrationEvents) =>
        new(
            _modules.Where(other => other != module).SelectMany(RootsOf),
            allowMatrixIntegrationEvents
                ? ProducersFor(module).Where(producer => producer != module).Select(IntegrationEventsOf)
                : []);

    /// <summary>The module whose slice contains <paramref name="ns"/> in any layer, or null.</summary>
    public string? ModuleOf(string? ns) =>
        _modules.FirstOrDefault(module => RootsOf(module).Any(root => NamespaceSet.Contains(root, ns)));

    /// <summary>
    /// The module whose <c>&lt;Module&gt;.IntegrationEvents</c> namespace (the module's public
    /// surface) contains <paramref name="ns"/>, or null.
    /// </summary>
    public string? IntegrationEventsModuleOf(string? ns) =>
        _modules.FirstOrDefault(module => NamespaceSet.Contains(IntegrationEventsOf(module), ns));

    /// <summary>
    /// The module whose slice of the integration-events layer (e.g. <c>Cotejo.Application.Ledger</c>)
    /// contains <paramref name="ns"/>, or null. That is where consumer handlers live (ADR-0008).
    /// </summary>
    public string? IntegrationEventsLayerModuleOf(string? ns) =>
        _modules.FirstOrDefault(module => NamespaceSet.Contains($"{integrationEventsRoot}.{module}", ns));

    /// <summary>
    /// A cycle in <paramref name="matrix"/> as the list of modules along it (first module repeated
    /// at the end), or an empty list when the matrix is acyclic.
    /// </summary>
    public static IReadOnlyList<string> FindCycle(IReadOnlyDictionary<string, string[]> matrix)
    {
        ArgumentNullException.ThrowIfNull(matrix);

        var done = new HashSet<string>(StringComparer.Ordinal);
        var path = new List<string>();

        foreach (var start in matrix.Keys.Order(StringComparer.Ordinal))
        {
            var cycle = Visit(start);
            if (cycle.Count > 0)
            {
                return cycle;
            }
        }

        return [];

        List<string> Visit(string module)
        {
            var onPath = path.IndexOf(module);
            if (onPath >= 0)
            {
                return [.. path[onPath..], module];
            }

            if (!done.Add(module))
            {
                return [];
            }

            path.Add(module);
            foreach (var producer in matrix.TryGetValue(module, out var producers) ? producers : [])
            {
                var cycle = Visit(producer);
                if (cycle.Count > 0)
                {
                    return cycle;
                }
            }

            path.RemoveAt(path.Count - 1);
            return [];
        }
    }

    private IEnumerable<string> RootsOf(string module) => _layerRoots.Select(root => $"{root}.{module}");

    private string IntegrationEventsOf(string module) =>
        $"{integrationEventsRoot}.{module}.{IntegrationEventsNamespace}";
}
