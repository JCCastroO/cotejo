using Cotejo.Application.Abstractions.Messaging;
using Cotejo.Application.Abstractions.MultiTenancy;
using Cotejo.Application.Tenancy.Resolution;
using Cotejo.Application.Modules;
using Cotejo.Application.Tenancy.IntegrationEvents;
using Cotejo.Application.Tenancy.ApiCredentials;
using Cotejo.Application.Tenancy.Platform;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Cotejo.Application.Tenancy;

/// <summary>
/// Marker and registration entry point of the Tenancy module's Application slice (ADR-0006, namespace
/// <c>Cotejo.Application.Tenancy</c>). Called from <c>AddApplication()</c>.
/// </summary>
public static class TenancyModule
{
    /// <summary>
    /// Registers the Tenancy module's Application services: its catalogue entry and the default API credential limit.
    /// Mediator handlers are found by the source generator in <c>AddApplication()</c>, so this never calls
    /// <c>AddMediator</c>.
    /// </summary>
    public static IServiceCollection AddTenancy(this IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);

        services.AddSingleton(new ModuleDescriptor("Tenancy", ModuleLayer.Application));

        // The Api replaces this default with ApiCredentials:MaxPerTenant (ADR-0013 section 5).
        services.TryAddSingleton(ApiCredentialLimit.Default);
        services.TryAddSingleton(TimeProvider.System);
        services.TryAddScoped<ApiCredentialAudit>();

        // Issue #136, ADR-0014 sections 10 and 11: the active-tenant check behind the ADR-0012 resolution seam.
        services.TryAddSingleton<TenantStatusCache>();
        services.TryAddScoped<ITenantResolver, ActiveTenantResolver>();

        // ADR-0013 section 7: intent and outcome of every credential operation, through the outbox.
        services.AddIntegrationEvent<ApiCredentialOperationRequested>("tenancy.api-credential-operation-requested.v1");
        services.AddIntegrationEvent<ApiCredentialOperationCompleted>("tenancy.api-credential-operation-completed.v1");

        // ADR-0014 section 8: intent and outcome of every onboarding, and the business event of an active tenant.
        services.AddIntegrationEvent<TenantOnboardingRequested>("tenancy.tenant-onboarding-requested.v1");
        services.AddIntegrationEvent<TenantOnboardingCompleted>("tenancy.tenant-onboarding-completed.v1");
        services.AddIntegrationEvent<TenantOnboarded>("tenancy.tenant-onboarded.v1");

        // ADR-0014 section 8: intent and outcome of every platform lifecycle action (suspend, reactivate, abandon, resend invite).
        services.TryAddScoped<TenantOperationAudit>();
        services.AddIntegrationEvent<TenantOperationRequested>("tenancy.tenant-operation-requested.v1");
        services.AddIntegrationEvent<TenantOperationCompleted>("tenancy.tenant-operation-completed.v1");

        return services;
    }
}
