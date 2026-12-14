using Cotejo.Application.Audit;
using Cotejo.Application.Modules;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Cotejo.Data.Audit;

/// <summary>
/// Marker and registration entry point of the Audit module's Data slice (ADR-0006, namespace
/// <c>Cotejo.Data.Audit</c>). Called from <c>AddData()</c>.
/// </summary>
public static class AuditModule
{
    /// <summary>Registers the Audit module's Data services: its catalogue entry and the append-only audit entry repository.</summary>
    public static IServiceCollection AddAuditData(this IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);

        services.AddSingleton(new ModuleDescriptor("Audit", ModuleLayer.Data));
        services.TryAddScoped<IAuditEntryRepository, AuditEntryRepository>();

        return services;
    }
}
