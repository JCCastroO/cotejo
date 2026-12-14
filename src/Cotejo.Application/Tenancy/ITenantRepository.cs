using Cotejo.Domain.Tenancy;

namespace Cotejo.Application.Tenancy;

/// <summary>
/// Repository of the <see cref="Tenant"/> aggregate (ADR-0014 sections 3 and 4). <c>Tenant</c> is the registry of
/// tenants, so the tenant query filter does not apply here: tenant principals read only their own row through
/// <see cref="GetByIdAsync"/>, with the id from <c>ITenantContext</c>.
/// </summary>
/// <remarks>
/// <see cref="ListAsync"/>, <see cref="CountAsync"/> and <see cref="FindByCnpjAsync"/> reach other tenants' rows. They are called only from
/// <c>Cotejo.Application.Tenancy.Platform</c> handlers; an architecture rule enforces it. Adding a method that
/// lists or searches tenants means adding it to that rule.
/// </remarks>
public interface ITenantRepository
{
    /// <summary>The unique index on the normalized CNPJ (ADR-0014 section 4); the name a unique violation reports.</summary>
    public const string CnpjUniqueConstraintName = "ux_tenants_cnpj";

    /// <summary>Stages a new tenant; <see cref="SaveChangesAsync"/> writes it, with any outbox rows of the scope.</summary>
    void Add(Tenant tenant);

    /// <summary>Gets a tenant by id, or <see langword="null"/>. Safe for a tenant principal, with its own id.</summary>
    Task<Tenant?> GetByIdAsync(Guid id, CancellationToken cancellationToken);

    /// <summary>Platform only. Finds the tenant holding the CNPJ, whatever its status, or <see langword="null"/>.</summary>
    Task<Tenant?> FindByCnpjAsync(Cnpj cnpj, CancellationToken cancellationToken);

    /// <summary>Platform only. Lists tenants of every status, oldest first, one page at a time.</summary>
    Task<IReadOnlyList<Tenant>> ListAsync(int skip, int take, CancellationToken cancellationToken);

    /// <summary>Platform only. Counts tenants of every status, for paging.</summary>
    Task<int> CountAsync(CancellationToken cancellationToken);

    /// <summary>
    /// Stages the deletion of a tenant. Only abandoning a <c>Pending</c> onboarding uses it (ADR-0014 section 5);
    /// deleting an active tenant and its data is out of scope.
    /// </summary>
    void Remove(Tenant tenant);

    /// <summary>Writes the staged changes and the scope's outbox rows in one transaction.</summary>
    Task SaveChangesAsync(CancellationToken cancellationToken);
}
