using Cotejo.Application.Abstractions.MultiTenancy;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace Cotejo.Data.MultiTenancy;

/// <summary>
/// Scoped wrapper that binds the scope's tenant to the pooled context each time the scope takes it from the pool,
/// and clears the binding before the pool gets it back (ADR-0012 section 5). The context itself never receives a
/// scoped service, so pooling and its single options constructor stay.
/// </summary>
/// <remarks>
/// When the scope has no tenant (relay, migrations, platform requests) the context stays unbound and the first
/// query on a tenant-owned type throws. The scope disposes the wrapper before it disposes the pool lease it
/// created earlier, which is what clears the binding first.
/// </remarks>
internal sealed class TenantBoundDbContextLease<TContext> : IDisposable
    where TContext : CotejoDbContext
{
    public TenantBoundDbContextLease(TContext context, ITenantContext tenantContext)
    {
        Context = context;
        if (tenantContext.TryGetTenantId(out var tenantId))
        {
            context.BindTenant(tenantId);
        }
    }

    public TContext Context { get; }

    public void Dispose() => Context.ClearTenant();
}

/// <summary>Registration of <see cref="TenantBoundDbContextLease{TContext}"/>.</summary>
public static class TenantBoundDbContextExtensions
{
    /// <summary>
    /// Replaces the scoped registration of <typeparamref name="TContext"/> (made by <c>AddNpgsqlDbContext</c> or
    /// <c>AddDbContextPool</c>, which must run first) with one that leases the pooled instance through the original
    /// registration and binds the scope's <see cref="ITenantContext"/> to it. Pooling and the execution strategy are
    /// untouched.
    /// </summary>
    public static IServiceCollection AddTenantBoundDbContext<TContext>(this IServiceCollection services)
        where TContext : CotejoDbContext
    {
        ArgumentNullException.ThrowIfNull(services);

        var original = services.LastOrDefault(d => d.ServiceType == typeof(TContext))
            ?? throw new InvalidOperationException(
                $"{typeof(TContext).Name} must be registered (AddNpgsqlDbContext or AddDbContextPool) before AddTenantBoundDbContext.");
        if (original is not { Lifetime: ServiceLifetime.Scoped, ImplementationFactory: { } innerFactory })
        {
            throw new InvalidOperationException(
                $"{typeof(TContext).Name} must be registered as a scoped factory registration to be tenant bound.");
        }

        services.Remove(original);
        services.AddScoped(sp => new TenantBoundDbContextLease<TContext>(
            (TContext)innerFactory(sp),
            sp.GetRequiredService<ITenantContext>()));
        services.AddScoped(sp => sp.GetRequiredService<TenantBoundDbContextLease<TContext>>().Context);
        return services;
    }
}
