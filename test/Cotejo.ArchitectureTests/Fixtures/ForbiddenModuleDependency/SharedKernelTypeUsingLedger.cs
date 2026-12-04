using Cotejo.ArchitectureTests.Fixtures.ForbiddenModuleDependency.Ledger;

namespace Cotejo.ArchitectureTests.Fixtures.ForbiddenModuleDependency.SharedKernel;

/// <summary>Stands in for a shared-kernel type that uses a module type, which ADR-0006 section 2 forbids.</summary>
internal sealed class SharedKernelTypeUsingLedger
{
    public static int Run() => new LedgerTypeUsingReconciliation().Run();
}
