using Microsoft.EntityFrameworkCore;

namespace Cotejo.Data;

/// <summary>
/// EF Core unit of work for Cotejo. Registered through <see cref="DependencyInjection.AddData"/>,
/// which enables DbContext pooling: keep the single options constructor and do not inject scoped
/// services here.
/// </summary>
public sealed class CotejoDbContext(DbContextOptions<CotejoDbContext> options) : DbContext(options)
{
    /// <summary>Applies every <see cref="IEntityTypeConfiguration{TEntity}"/> of <c>Cotejo.Data</c>.</summary>
    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        modelBuilder.ApplyConfigurationsFromAssembly(typeof(CotejoDbContext).Assembly);
    }
}
