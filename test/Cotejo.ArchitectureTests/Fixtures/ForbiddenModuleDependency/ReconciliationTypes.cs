namespace Cotejo.ArchitectureTests.Fixtures.ForbiddenModuleDependency.Reconciliation
{
    /// <summary>Stands in for a private type of the Reconciliation module.</summary>
    internal sealed class ReconciliationEngine
    {
        public int Run() => 0;
    }
}

namespace Cotejo.ArchitectureTests.Fixtures.ForbiddenModuleDependency.Reconciliation.IntegrationEvents
{
    /// <summary>Stands in for an integration event of the Reconciliation module (its public surface).</summary>
    internal sealed record MatchLinkCreated(Guid MatchLinkId);
}
