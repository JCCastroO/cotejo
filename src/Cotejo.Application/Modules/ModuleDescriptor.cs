namespace Cotejo.Application.Modules;

/// <summary>
/// One entry of the module catalogue: a module (spec 0001, ADR-0006) registered in one layer.
/// Each per-module registration method adds one as a singleton; the catalogue is the
/// <c>IEnumerable&lt;ModuleDescriptor&gt;</c> resolved from DI.
/// </summary>
/// <param name="Name">The module name, e.g. <c>Ledger</c>.</param>
/// <param name="Layer">The layer whose registration added this entry.</param>
public sealed record ModuleDescriptor(string Name, ModuleLayer Layer);
