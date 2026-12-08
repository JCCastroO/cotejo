using Microsoft.EntityFrameworkCore;

namespace Cotejo.ArchitectureTests.Fixtures.ForbiddenIgnoreQueryFilters;

/// <summary>
/// Stands in for code that reads every tenant's rows itself instead of going through the one bypass API in
/// <c>Cotejo.Data.MultiTenancy</c>. The violation-proof test points the real rule at this namespace and expects it to fail.
/// </summary>
internal sealed class TypeCallingIgnoreQueryFilters
{
    public static IQueryable<T> Everything<T>(IQueryable<T> query)
        where T : class => query.IgnoreQueryFilters(["tenant"]);
}
