using Cotejo.Application.Modules;
using Microsoft.Extensions.DependencyInjection;

namespace Cotejo.Application.Closing;

/// <summary>
/// Marker and registration entry point of the Closing module's Application slice (ADR-0006, namespace
/// <c>Cotejo.Application.Closing</c>). Called from <c>AddApplication()</c>.
/// </summary>
public static class ClosingModule
{
    /// <summary>
    /// Registers the Closing module's Application services: today only its catalogue entry. Mediator
    /// handlers are found by the source generator in <c>AddApplication()</c>, so this never calls
    /// <c>AddMediator</c>. The module's integration events are registered here, with
    /// <c>services.AddIntegrationEvent&lt;TEvent&gt;("closing.&lt;event-kebab&gt;.v&lt;N&gt;")</c> (ADR-0008).
    /// </summary>
    public static IServiceCollection AddClosing(this IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);

        services.AddSingleton(new ModuleDescriptor("Closing", ModuleLayer.Application));

        return services;
    }
}
