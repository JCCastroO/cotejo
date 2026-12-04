using Cotejo.ArchitectureTests.Fixtures.ForbiddenModuleDependency.Reconciliation;
using Cotejo.ArchitectureTests.Fixtures.ForbiddenModuleDependency.Reconciliation.IntegrationEvents;

namespace Cotejo.ArchitectureTests.Fixtures.ForbiddenModuleDependency.Ledger;

/// <summary>
/// Stands in for a Ledger type that knows Reconciliation: a field of a private Reconciliation type
/// and, only inside a method body, one of its integration events. The ADR-0006 matrix has no
/// Ledger &lt;- Reconciliation edge, so both are violations.
/// </summary>
internal sealed class LedgerTypeUsingReconciliation
{
    private readonly ReconciliationEngine _engine = new();

    public int Run() => _engine.Run();

    public static Guid Publish() => new MatchLinkCreated(Guid.Empty).MatchLinkId;
}
