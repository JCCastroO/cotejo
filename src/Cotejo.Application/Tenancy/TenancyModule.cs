using Cotejo.Application.Modules;
using Microsoft.Extensions.DependencyInjection;

namespace Cotejo.Application.Tenancy;

/// <summary>
/// Marker and registration entry point of the Tenancy module's Application slice (ADR-0006, namespace
/// <c>Cotejo.Application.Tenancy</c>). Called from <c>AddApplication()</c>.
/// </summary>
public static class TenancyModule
{
    /// <summary>
    /// Registers the Tenancy module's Application services: today only its catalogue entry. Mediator
    /// handlers are found by the source generator in <c>AddApplication()</c>, so this never calls
    /// <c>AddMediator</c>. The module's integration events are registered here, with
    /// <c>services.AddIntegrationEvent&lt;TEvent&gt;("tenancy.&lt;event-kebab&gt;.v&lt;N&gt;")</c> (ADR-0008).
    /// </summary>
    public static IServiceCollection AddTenancy(this IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);

        services.AddSingleton(new ModuleDescriptor("Tenancy", ModuleLayer.Application));

        return services;
    }
}
