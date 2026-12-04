using Cotejo.Data;

namespace Cotejo.ArchitectureTests.Fixtures.ForbiddenDataUsage;

/// <summary>
/// Stands in for a Domain type that uses the Data layer. The violation-proof tests point the real
/// type rule at this namespace and expect it to fail.
/// </summary>
internal sealed class DomainTypeUsingDbContext
{
    public static int CountTrackedEntries(CotejoDbContext context) => context.ChangeTracker.Entries().Count();
}
