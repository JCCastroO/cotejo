using Cotejo.Application.Abstractions.Messaging;
using Cotejo.Application.Modules;
using Cotejo.Application.Tenancy.IntegrationEvents;
using Microsoft.Extensions.DependencyInjection;

namespace Cotejo.Application.Audit;

/// <summary>
/// Marker and registration entry point of the Audit module's Application slice (ADR-0006, namespace
/// <c>Cotejo.Application.Audit</c>). Called from <c>AddApplication()</c>.
/// </summary>
public static class AuditModule
{
    /// <summary>
    /// Registers the Audit module's Application services: its catalogue entry and its consumers
    /// (<c>audit.credential-operations</c>, <c>audit.tenant-onboarding</c>; ADR-0013 section 7, ADR-0014 section 8).
    /// Mediator handlers are found by the source generator in <c>AddApplication()</c>, so this never calls
    /// <c>AddMediator</c>. The module's own integration events would be registered here, with
    /// <c>services.AddIntegrationEvent&lt;TEvent&gt;("audit.&lt;event-kebab&gt;.v&lt;N&gt;")</c> (ADR-0008); it has none.
    /// </summary>
    public static IServiceCollection AddAudit(this IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);

        services.AddSingleton(new ModuleDescriptor("Audit", ModuleLayer.Application));

        // ADR-0006 matrix: Audit may handle the events of every other module.
        services.AddIntegrationEventHandler<ApiCredentialOperationRequested, CredentialOperationsConsumer>();
        services.AddIntegrationEventHandler<ApiCredentialOperationCompleted, CredentialOperationsConsumer>();
        services.AddIntegrationEventHandler<TenantOnboardingRequested, TenantOnboardingConsumer>();
        services.AddIntegrationEventHandler<TenantOnboardingCompleted, TenantOnboardingConsumer>();

        return services;
    }
}
