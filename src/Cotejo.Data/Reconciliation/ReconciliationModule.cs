using Cotejo.Application.Modules;
using Microsoft.Extensions.DependencyInjection;

namespace Cotejo.Data.Reconciliation;

/// <summary>
/// Marker and registration entry point of the Reconciliation module's Data slice (ADR-0006, namespace
/// <c>Cotejo.Data.Reconciliation</c>). Called from <c>AddData()</c>.
/// </summary>
public static class ReconciliationModule
{
    /// <summary>Registers the Reconciliation module's Data services: today only its catalogue entry.</summary>
    public static IServiceCollection AddReconciliationData(this IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);

        services.AddSingleton(new ModuleDescriptor("Reconciliation", ModuleLayer.Data));

        return services;
    }
}
