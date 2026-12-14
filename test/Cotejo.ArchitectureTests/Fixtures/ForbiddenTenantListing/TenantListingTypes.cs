using Cotejo.Application.Tenancy;
using Cotejo.Domain.Tenancy;

namespace Cotejo.ArchitectureTests.Fixtures.ForbiddenTenantListing.Outside
{
    /// <summary>
    /// Stands in for a tenant-facing handler that lists or searches tenants. The violation-proof test points the real
    /// rule at this namespace and expects it to fail.
    /// </summary>
    internal sealed class TenantFacingHandlerListingTenants(ITenantRepository repository)
    {
        public Task<IReadOnlyList<Tenant>> Run(CancellationToken cancellationToken) =>
            repository.ListAsync(0, 10, cancellationToken);

        public Task<Tenant?> Find(Cnpj cnpj, CancellationToken cancellationToken) =>
            repository.FindByCnpjAsync(cnpj, cancellationToken);
    }

    /// <summary>Calls only the methods a tenant principal may use.</summary>
    internal sealed class TenantFacingHandlerReadingItsOwnRow(ITenantRepository repository)
    {
        public Task<Tenant?> Run(Guid id, CancellationToken cancellationToken) => repository.GetByIdAsync(id, cancellationToken);
    }
}

namespace Cotejo.ArchitectureTests.Fixtures.ForbiddenTenantListing.Platform
{
    /// <summary>Stands in for a platform handler: the allowed namespace in the positive proof.</summary>
    internal sealed class PlatformHandlerListingTenants(ITenantRepository repository)
    {
        public Task<IReadOnlyList<Tenant>> Run(CancellationToken cancellationToken) =>
            repository.ListAsync(0, 10, cancellationToken);
    }
}
