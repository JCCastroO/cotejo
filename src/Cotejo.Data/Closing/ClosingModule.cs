using Cotejo.Application.Modules;
using Microsoft.Extensions.DependencyInjection;

namespace Cotejo.Data.Closing;

/// <summary>
/// Marker and registration entry point of the Closing module's Data slice (ADR-0006, namespace
/// <c>Cotejo.Data.Closing</c>). Called from <c>AddData()</c>.
/// </summary>
public static class ClosingModule
{
    /// <summary>Registers the Closing module's Data services: today only its catalogue entry.</summary>
    public static IServiceCollection AddClosingData(this IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);

        services.AddSingleton(new ModuleDescriptor("Closing", ModuleLayer.Data));

        return services;
    }
}
