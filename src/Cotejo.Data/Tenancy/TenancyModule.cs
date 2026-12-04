using Cotejo.Application.Modules;
using Microsoft.Extensions.DependencyInjection;

namespace Cotejo.Data.Tenancy;

/// <summary>
/// Marker and registration entry point of the Tenancy module's Data slice (ADR-0006, namespace
/// <c>Cotejo.Data.Tenancy</c>). Called from <c>AddData()</c>.
/// </summary>
public static class TenancyModule
{
    /// <summary>Registers the Tenancy module's Data services: today only its catalogue entry.</summary>
    public static IServiceCollection AddTenancyData(this IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);

        services.AddSingleton(new ModuleDescriptor("Tenancy", ModuleLayer.Data));

        return services;
    }
}
