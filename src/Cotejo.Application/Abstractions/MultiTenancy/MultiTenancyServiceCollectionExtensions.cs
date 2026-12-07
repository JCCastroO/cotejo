using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Cotejo.Application.Abstractions.MultiTenancy;

internal static class MultiTenancyServiceCollectionExtensions
{
    /// <summary>One scoped holder, exposed as the read and the write side (ADR-0012 section 1).</summary>
    public static IServiceCollection AddTenantContext(this IServiceCollection services)
    {
        services.TryAddScoped<TenantContext>();
        services.TryAddScoped<ITenantContext>(sp => sp.GetRequiredService<TenantContext>());
        services.TryAddScoped<ITenantContextSetter>(sp => sp.GetRequiredService<TenantContext>());
        services.TryAddScoped<CurrentActor>();
        services.TryAddScoped<ICurrentActor>(sp => sp.GetRequiredService<CurrentActor>());
        services.TryAddScoped<ICurrentActorSetter>(sp => sp.GetRequiredService<CurrentActor>());
        return services;
    }
}
