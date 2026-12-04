using Cotejo.ArchitectureTests.Fixtures.ForbiddenModuleDependency.Reconciliation;
using Cotejo.ArchitectureTests.Fixtures.ForbiddenModuleDependency.Reconciliation.IntegrationEvents;

namespace Cotejo.ArchitectureTests.Fixtures.ForbiddenModuleDependency.Closing.Projections
{
    /// <summary>
    /// Stands in for a Closing consumer of a Reconciliation integration event: allowed, because the
    /// ADR-0006 matrix has the Closing &lt;- Reconciliation edge.
    /// </summary>
    internal sealed class ClosingTypeUsingReconciliationIntegrationEvent
    {
        public static Guid Handle(MatchLinkCreated integrationEvent) => integrationEvent.MatchLinkId;
    }
}

namespace Cotejo.ArchitectureTests.Fixtures.ForbiddenModuleDependency.Closing.Engine
{
    /// <summary>
    /// Stands in for a Closing type that uses a private Reconciliation type: forbidden even though
    /// the matrix has the Closing &lt;- Reconciliation edge, which only opens <c>IntegrationEvents</c>.
    /// </summary>
    internal sealed class ClosingTypeUsingReconciliationEngine
    {
        public static int Run() => new ReconciliationEngine().Run();
    }
}
