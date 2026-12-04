using Cotejo.Application.Modules;
using Microsoft.Extensions.DependencyInjection;

namespace Cotejo.Application.Insights;

/// <summary>
/// Marker and registration entry point of the Insights module's Application slice (ADR-0006, namespace
/// <c>Cotejo.Application.Insights</c>). Called from <c>AddApplication()</c>.
/// </summary>
public static class InsightsModule
{
    /// <summary>
    /// Registers the Insights module's Application services: today only its catalogue entry. Mediator
    /// handlers are found by the source generator in <c>AddApplication()</c>, so this never calls
    /// <c>AddMediator</c>.
    /// </summary>
    public static IServiceCollection AddInsights(this IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);

        services.AddSingleton(new ModuleDescriptor("Insights", ModuleLayer.Application));

        return services;
    }
}
