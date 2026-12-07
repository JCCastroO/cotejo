using Cotejo.Application.Modules;
using Cotejo.Application.Tenancy.ApiCredentials;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Cotejo.Application.Tenancy;

/// <summary>
/// Marker and registration entry point of the Tenancy module's Application slice (ADR-0006, namespace
/// <c>Cotejo.Application.Tenancy</c>). Called from <c>AddApplication()</c>.
/// </summary>
public static class TenancyModule
{
    /// <summary>
    /// Registers the Tenancy module's Application services: its catalogue entry and the default API credential limit.
    /// Mediator handlers are found by the source generator in <c>AddApplication()</c>, so this never calls
    /// <c>AddMediator</c>.
    /// </summary>
    public static IServiceCollection AddTenancy(this IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);

        services.AddSingleton(new ModuleDescriptor("Tenancy", ModuleLayer.Application));

        // The Api replaces this default with ApiCredentials:MaxPerTenant (ADR-0013 section 5).
        services.TryAddSingleton(ApiCredentialLimit.Default);
        services.TryAddSingleton(TimeProvider.System);

        return services;
    }
}
