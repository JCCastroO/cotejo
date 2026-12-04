using Cotejo.Application.Modules;
using Microsoft.Extensions.DependencyInjection;

namespace Cotejo.Data.Insights;

/// <summary>
/// Marker and registration entry point of the Insights module's Data slice (ADR-0006, namespace
/// <c>Cotejo.Data.Insights</c>). Called from <c>AddData()</c>.
/// </summary>
public static class InsightsModule
{
    /// <summary>Registers the Insights module's Data services: today only its catalogue entry.</summary>
    public static IServiceCollection AddInsightsData(this IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);

        services.AddSingleton(new ModuleDescriptor("Insights", ModuleLayer.Data));

        return services;
    }
}
