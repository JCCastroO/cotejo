using Cotejo.Data.MultiTenancy;
using Cotejo.Domain.Abstractions;
using Microsoft.EntityFrameworkCore;

namespace Cotejo.Data;

/// <summary>
/// EF Core unit of work for Cotejo. Registered through <see cref="DependencyInjection.AddData"/>,
/// which enables DbContext pooling: keep the single public options constructor and do not inject scoped
/// services here. The tenant reaches the context through <see cref="TenantBoundDbContextExtensions"/> each time a
/// scope takes it from the pool (ADR-0012 section 5), never through the constructor.
/// </summary>
/// <remarks>
/// Not sealed only so integration tests can add a test entity in a subclass; production code never derives from it.
/// </remarks>
public class CotejoDbContext : DbContext
{
    private Guid? _boundTenantId;

    /// <summary>The one constructor the pool uses.</summary>
    public CotejoDbContext(DbContextOptions<CotejoDbContext> options)
        : base(options)
    {
    }

    /// <summary>For test-only subclasses registered with their own options type; not used by the pool.</summary>
    protected CotejoDbContext(DbContextOptions options)
        : base(options)
    {
    }

    /// <summary>
    /// The tenant bound to this lease. Throws <see cref="InvalidOperationException"/> when none is bound, so a
    /// query on a tenant-owned type or a save of one fails closed. Read by the tenant query filter.
    /// </summary>
    internal Guid CurrentTenantId =>
        _boundTenantId ?? throw new InvalidOperationException(
            "No tenant is bound to this DbContext; tenant-owned data cannot be queried or saved without one.");

    internal void BindTenant(Guid tenantId)
    {
        if (tenantId == Guid.Empty)
        {
            throw new ArgumentException("The tenant id must not be empty.", nameof(tenantId));
        }

        _boundTenantId = tenantId;
    }

    internal void ClearTenant() => _boundTenantId = null;

    /// <summary>
    /// Applies every <see cref="IEntityTypeConfiguration{TEntity}"/> of <c>Cotejo.Data</c>, then the tenant
    /// query filter to every <see cref="ITenantOwned"/> entity type. A subclass configures its own entities
    /// first and then calls this.
    /// </summary>
    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        modelBuilder.ApplyConfigurationsFromAssembly(typeof(CotejoDbContext).Assembly);
        modelBuilder.ApplyTenantQueryFilters(this);
    }

    /// <inheritdoc />
    /// <exception cref="InvalidOperationException">A tenant-owned entry breaks the tenant rules (ADR-0012 section 5).</exception>
    public override int SaveChanges(bool acceptAllChangesOnSuccess)
    {
        EnsureTenantOwnedChangesAllowed();
        return base.SaveChanges(acceptAllChangesOnSuccess);
    }

    /// <inheritdoc />
    /// <exception cref="InvalidOperationException">A tenant-owned entry breaks the tenant rules (ADR-0012 section 5).</exception>
    public override Task<int> SaveChangesAsync(bool acceptAllChangesOnSuccess, CancellationToken cancellationToken = default)
    {
        EnsureTenantOwnedChangesAllowed();
        return base.SaveChangesAsync(acceptAllChangesOnSuccess, cancellationToken);
    }

    // For every Added, Modified or Deleted tenant-owned entry: the TenantId must be the bound tenant and must not
    // have changed. Messages carry no tenant id (ADR-0010 section 10).
    private void EnsureTenantOwnedChangesAllowed()
    {
        foreach (var entry in ChangeTracker.Entries<ITenantOwned>())
        {
            if (entry.State is not (EntityState.Added or EntityState.Modified or EntityState.Deleted))
            {
                continue;
            }

            var tenantId = entry.Entity.TenantId;
            if (tenantId == Guid.Empty || tenantId != CurrentTenantId)
            {
                throw new InvalidOperationException(
                    $"A {entry.Metadata.ClrType.Name} entry belongs to a different tenant than the one bound to this "
                    + "DbContext, or has no tenant; it is not saved.");
            }

            if (entry.State == EntityState.Modified
                && entry.Property(nameof(ITenantOwned.TenantId)).OriginalValue is Guid original
                && original != tenantId)
            {
                throw new InvalidOperationException(
                    $"The tenant of a {entry.Metadata.ClrType.Name} entry changed; a row never moves between tenants.");
            }
        }
    }
}
