using Cotejo.Application.Tenancy;
using Cotejo.Domain.Tenancy;
using Microsoft.EntityFrameworkCore;

namespace Cotejo.Data.Tenancy;

/// <summary>
/// EF Core implementation of <see cref="ITenantRepository"/>. <see cref="Tenant"/> is not tenant-owned, so the
/// tenant query filter and the save guard do not apply, and the context needs no tenant bound.
/// </summary>
internal sealed class TenantRepository(CotejoDbContext context) : ITenantRepository
{
    public void Add(Tenant tenant)
    {
        ArgumentNullException.ThrowIfNull(tenant);
        context.Set<Tenant>().Add(tenant);
    }

    public Task<Tenant?> GetByIdAsync(Guid id, CancellationToken cancellationToken) =>
        context.Set<Tenant>().FirstOrDefaultAsync(tenant => tenant.Id == id, cancellationToken);

    public Task<Tenant?> FindByCnpjAsync(Cnpj cnpj, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(cnpj);
        return context.Set<Tenant>().FirstOrDefaultAsync(tenant => tenant.Cnpj == cnpj, cancellationToken);
    }

    public async Task<IReadOnlyList<Tenant>> ListAsync(int skip, int take, CancellationToken cancellationToken)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(skip);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(take);

        return await context.Set<Tenant>()
            .OrderBy(tenant => tenant.CreatedAt)
            .ThenBy(tenant => tenant.Id)
            .Skip(skip)
            .Take(take)
            .ToListAsync(cancellationToken)
            .ConfigureAwait(false);
    }

    public Task<int> CountAsync(CancellationToken cancellationToken) =>
        context.Set<Tenant>().CountAsync(cancellationToken);

    public void Remove(Tenant tenant)
    {
        ArgumentNullException.ThrowIfNull(tenant);
        context.Set<Tenant>().Remove(tenant);
    }

    public Task SaveChangesAsync(CancellationToken cancellationToken) => context.SaveChangesAsync(cancellationToken);
}
