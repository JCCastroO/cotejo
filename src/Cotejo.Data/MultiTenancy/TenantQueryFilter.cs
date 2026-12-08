using System.Linq.Expressions;
using System.Reflection;
using Cotejo.Domain.Abstractions;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata;

namespace Cotejo.Data.MultiTenancy;

/// <summary>
/// The named EF Core 10 query filter that scopes every <see cref="ITenantOwned"/> entity type to the tenant bound
/// to the <see cref="CotejoDbContext"/> (ADR-0012 section 5).
/// </summary>
public static class TenantQueryFilter
{
    /// <summary>The filter name; <c>IgnoreQueryFilters([Name])</c> drops this filter and no other.</summary>
    public const string Name = "tenant";

    private static readonly MethodInfo BuildMethod =
        typeof(TenantQueryFilter).GetMethod(nameof(Build), BindingFlags.NonPublic | BindingFlags.Static)!;

    /// <summary>
    /// Adds the <see cref="Name"/> filter to every root, non-owned entity type that implements
    /// <see cref="ITenantOwned"/>. Call it after every entity of the model is configured, so a module cannot forget
    /// the filter. The filter reads <see cref="CotejoDbContext.CurrentTenantId"/> of the context running the query
    /// (so the compiled query is shared between tenants) and throws when no tenant is bound.
    /// </summary>
    public static ModelBuilder ApplyTenantQueryFilters(this ModelBuilder modelBuilder, CotejoDbContext context)
    {
        ArgumentNullException.ThrowIfNull(modelBuilder);
        ArgumentNullException.ThrowIfNull(context);

        foreach (var entityType in modelBuilder.Model.GetEntityTypes().ToList())
        {
            if (!IsFilterRoot(entityType))
            {
                continue;
            }

            var filter = (LambdaExpression)BuildMethod.MakeGenericMethod(entityType.ClrType).Invoke(null, [context])!;
            modelBuilder.Entity(entityType.ClrType).HasQueryFilter(Name, filter);
        }

        return modelBuilder;
    }

    private static bool IsFilterRoot(IMutableEntityType entityType) =>
        !entityType.IsOwned()
        && entityType.BaseType is null
        && typeof(ITenantOwned).IsAssignableFrom(entityType.ClrType);

    private static Expression<Func<T, bool>> Build<T>(CotejoDbContext context)
        where T : class, ITenantOwned =>
        entity => entity.TenantId == context.CurrentTenantId;
}
