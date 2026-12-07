using Cotejo.Application.Abstractions.Behaviors;
using Cotejo.Application.Abstractions.Messaging;
using Cotejo.Application.Abstractions.MultiTenancy;
using Cotejo.Application.Abstractions.Telemetry;
using Cotejo.Application.Audit;
using Cotejo.Application.Closing;
using Cotejo.Application.Contracts;
using Cotejo.Application.Ingestion;
using Cotejo.Application.Insights;
using Cotejo.Application.Ledger;
using Cotejo.Application.Reconciliation;
using Cotejo.Application.Tenancy;
using FluentValidation;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Cotejo.Application;

/// <summary>
/// Registers the Application layer services. The Api composes it via <c>builder.Services.AddApplication()</c>.
/// </summary>
public static class DependencyInjection
{
    /// <summary>
    /// Registers the mediator (ADR-0001) with a scoped lifetime, so handlers can depend on scoped
    /// services such as a DbContext. The source generator scans only this assembly for requests,
    /// handlers and notifications at compile time and generates the registrations.
    /// The logging and tracing behaviour is the first (outermost) entry of <c>PipelineBehaviors</c>; later
    /// behaviours are appended after it.
    /// The singleton <see cref="ApplicationMetrics"/> needs an <c>IMeterFactory</c> in the container, which
    /// the generic host provides (ADR-0010 section 6).
    /// Also registers every FluentValidation validator declared in this assembly (ADR-0005),
    /// with the library's default scoped lifetime.
    /// Then calls each module's registration (ADR-0006), which adds the module's
    /// <see cref="Modules.ModuleDescriptor"/> to the module catalogue. Module registrations never
    /// call <c>AddMediator</c>: the single call here already covers every module's handlers.
    /// The single <see cref="IntegrationEventRegistry"/> (ADR-0008) is added before the modules, which
    /// register their integration events in it with <c>AddIntegrationEvent</c>. The singleton
    /// <see cref="IIntegrationEventDispatcher"/> delivers integration events to the consumer handlers,
    /// each in its own DI scope.
    /// </summary>
    public static IServiceCollection AddApplication(this IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);

        services.TryAddSingleton<ApplicationMetrics>();

        services.AddMediator(options =>
        {
            options.ServiceLifetime = ServiceLifetime.Scoped;
            options.Assemblies = [typeof(DependencyInjection)];
            options.PipelineBehaviors = [typeof(LoggingTracingBehavior<,>)];
        });

        services.AddValidatorsFromAssembly(typeof(DependencyInjection).Assembly);

        services.AddTenantContext();

        services.AddIntegrationEventRegistry();
        services.AddIntegrationEventDispatcher();

        services
            .AddTenancy()
            .AddContracts()
            .AddIngestion()
            .AddLedger()
            .AddReconciliation()
            .AddClosing()
            .AddInsights()
            .AddAudit();

        return services;
    }
}
