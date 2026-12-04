using Cotejo.Application.Modules;
using Microsoft.Extensions.DependencyInjection;

namespace Cotejo.Data.Ledger;

/// <summary>
/// Marker and registration entry point of the Ledger module's Data slice (ADR-0006, namespace
/// <c>Cotejo.Data.Ledger</c>). Called from <c>AddData()</c>.
/// </summary>
public static class LedgerModule
{
    /// <summary>Registers the Ledger module's Data services: today only its catalogue entry.</summary>
    public static IServiceCollection AddLedgerData(this IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);

        services.AddSingleton(new ModuleDescriptor("Ledger", ModuleLayer.Data));

        return services;
    }
}
