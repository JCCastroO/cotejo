using Cotejo.Application.Modules;
using Cotejo.Application.Tenancy;
using Cotejo.Application.Tenancy.Onboarding;
using Cotejo.Data.Seeding;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Cotejo.Data.Tenancy;

/// <summary>
/// Marker and registration entry point of the Tenancy module's Data slice (ADR-0006, namespace
/// <c>Cotejo.Data.Tenancy</c>). Called from <c>AddData()</c>.
/// </summary>
public static class TenancyModule
{
    /// <summary>
    /// Registers the Tenancy module's Data services: its catalogue entry, the tenant and onboarding request repositories and the Development
    /// tenant seeder (which runs only when <c>AddData()</c>'s startup seeding is on).
    /// </summary>
    public static IServiceCollection AddTenancyData(this IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);

        services.AddSingleton(new ModuleDescriptor("Tenancy", ModuleLayer.Data));
        services.TryAddScoped<ITenantRepository, TenantRepository>();
        services.TryAddScoped<IOnboardingRequestRepository, OnboardingRequestRepository>();
        services.TryAddEnumerable(ServiceDescriptor.Singleton<IDevelopmentSeeder, TenancyDevelopmentSeeder>());

        return services;
    }
}
