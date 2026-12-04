using Cotejo.Application.Modules;
using Microsoft.Extensions.DependencyInjection;

namespace Cotejo.Data.Ingestion;

/// <summary>
/// Marker and registration entry point of the Ingestion module's Data slice (ADR-0006, namespace
/// <c>Cotejo.Data.Ingestion</c>). Called from <c>AddData()</c>.
/// </summary>
public static class IngestionModule
{
    /// <summary>Registers the Ingestion module's Data services: today only its catalogue entry.</summary>
    public static IServiceCollection AddIngestionData(this IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);

        services.AddSingleton(new ModuleDescriptor("Ingestion", ModuleLayer.Data));

        return services;
    }
}
