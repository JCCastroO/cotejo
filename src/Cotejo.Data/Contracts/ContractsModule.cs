using Cotejo.Application.Modules;
using Microsoft.Extensions.DependencyInjection;

namespace Cotejo.Data.Contracts;

/// <summary>
/// Marker and registration entry point of the Contracts module's Data slice (ADR-0006, namespace
/// <c>Cotejo.Data.Contracts</c>). Called from <c>AddData()</c>.
/// </summary>
public static class ContractsModule
{
    /// <summary>Registers the Contracts module's Data services: today only its catalogue entry.</summary>
    public static IServiceCollection AddContractsData(this IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);

        services.AddSingleton(new ModuleDescriptor("Contracts", ModuleLayer.Data));

        return services;
    }
}
