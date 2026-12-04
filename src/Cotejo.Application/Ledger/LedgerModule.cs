using Cotejo.Application.Modules;
using Microsoft.Extensions.DependencyInjection;

namespace Cotejo.Application.Ledger;

/// <summary>
/// Marker and registration entry point of the Ledger module's Application slice (ADR-0006, namespace
/// <c>Cotejo.Application.Ledger</c>). Called from <c>AddApplication()</c>.
/// </summary>
public static class LedgerModule
{
    /// <summary>
    /// Registers the Ledger module's Application services: today only its catalogue entry. Mediator
    /// handlers are found by the source generator in <c>AddApplication()</c>, so this never calls
    /// <c>AddMediator</c>.
    /// </summary>
    public static IServiceCollection AddLedger(this IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);

        services.AddSingleton(new ModuleDescriptor("Ledger", ModuleLayer.Application));

        return services;
    }
}
