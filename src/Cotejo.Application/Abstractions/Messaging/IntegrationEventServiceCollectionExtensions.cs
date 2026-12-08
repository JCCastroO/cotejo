using Cotejo.Application.Abstractions.MultiTenancy;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Cotejo.Application.Abstractions.Messaging;

/// <summary>
/// Registers integration events in the single <see cref="IntegrationEventRegistry"/> of a service
/// collection. Modules call <see cref="AddIntegrationEvent{TEvent}"/> from their registration method
/// (ADR-0006), e.g. <c>services.AddIntegrationEvent&lt;ChargeRecorded&gt;("ledger.charge-recorded.v1")</c>
/// in <c>AddLedger()</c>.
/// </summary>
public static class IntegrationEventServiceCollectionExtensions
{
    /// <summary>
    /// Adds the <see cref="IntegrationEventRegistry"/> singleton if the collection has none yet.
    /// Called by <c>AddApplication()</c>; safe to call more than once.
    /// </summary>
    public static IServiceCollection AddIntegrationEventRegistry(this IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);

        GetOrAddRegistry(services);
        return services;
    }

    /// <summary>
    /// Adds the <see cref="IIntegrationEventDispatcher"/> as a singleton <see cref="IntegrationEventDispatcher"/>
    /// if the collection has none yet. It creates its own scope per handler, so it does not depend on a
    /// scope itself. Also adds the <see cref="IntegrationEventHandlerRegistry"/> it reads. Called by
    /// <c>AddApplication()</c>; safe to call more than once.
    /// </summary>
    public static IServiceCollection AddIntegrationEventDispatcher(this IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);

        GetOrAddInstance<IntegrationEventHandlerRegistry>(services, nameof(AddIntegrationEventHandler));

        // Each handler scope gets its tenant from the event (ADR-0012 section 2).
        services.AddTenantContext();
        if (!services.Any(descriptor => descriptor.ServiceType == typeof(IIntegrationEventDispatcher)))
        {
            services.AddSingleton<IIntegrationEventDispatcher, IntegrationEventDispatcher>();
        }

        return services;
    }

    /// <summary>
    /// Registers <typeparamref name="THandler"/> as a consumer of <typeparamref name="TEvent"/>: adds it
    /// to the <see cref="IntegrationEventHandlerRegistry"/> (adding the registry if needed) and registers
    /// it scoped under its concrete type, so the dispatcher resolves exactly this handler in its scope.
    /// A handler class that consumes several events is registered once per event.
    /// </summary>
    /// <remarks>
    /// This is the only way to register a handler the dispatcher runs: a handler registered only as
    /// <c>IIntegrationEventHandler&lt;TEvent&gt;</c> through plain DI is not dispatched.
    /// </remarks>
    /// <exception cref="InvalidOperationException">The handler is already registered for the event.</exception>
    public static IServiceCollection AddIntegrationEventHandler<TEvent, THandler>(this IServiceCollection services)
        where TEvent : IIntegrationEvent
        where THandler : class, IIntegrationEventHandler<TEvent>
    {
        ArgumentNullException.ThrowIfNull(services);

        GetOrAddInstance<IntegrationEventHandlerRegistry>(services, nameof(AddIntegrationEventHandler))
            .Register<TEvent, THandler>();
        services.TryAddScoped<THandler>();
        return services;
    }

    /// <summary>
    /// Registers <typeparamref name="TEvent"/> under <paramref name="name"/> in the collection's
    /// registry, adding the registry if needed. The registry rules are checked immediately, so an
    /// invalid or duplicated registration fails at startup.
    /// </summary>
    /// <exception cref="ArgumentException">The name is malformed or does not match the event's module.</exception>
    /// <exception cref="InvalidOperationException">The name or the type is already registered.</exception>
    public static IServiceCollection AddIntegrationEvent<TEvent>(this IServiceCollection services, string name)
        where TEvent : class, IIntegrationEvent
    {
        ArgumentNullException.ThrowIfNull(services);

        GetOrAddRegistry(services).Register<TEvent>(name);
        return services;
    }

    private static IntegrationEventRegistry GetOrAddRegistry(IServiceCollection services)
    {
        var existing = services.LastOrDefault(descriptor => descriptor.ServiceType == typeof(IntegrationEventRegistry));
        if (existing is not null)
        {
            return existing.ImplementationInstance as IntegrationEventRegistry
                ?? throw new InvalidOperationException(
                    $"{nameof(IntegrationEventRegistry)} must be registered as an instance through "
                    + $"{nameof(AddIntegrationEventRegistry)} or {nameof(AddIntegrationEvent)}.");
        }

        var registry = new IntegrationEventRegistry();
        services.AddSingleton(registry);
        return registry;
    }

    private static TRegistry GetOrAddInstance<TRegistry>(IServiceCollection services, string registeringMethod)
        where TRegistry : class, new()
    {
        var existing = services.LastOrDefault(descriptor => descriptor.ServiceType == typeof(TRegistry));
        if (existing is not null)
        {
            return existing.ImplementationInstance as TRegistry
                ?? throw new InvalidOperationException(
                    $"{typeof(TRegistry).Name} must be registered as an instance through "
                    + $"{nameof(AddIntegrationEventDispatcher)} or {registeringMethod}.");
        }

        var registry = new TRegistry();
        services.AddSingleton(registry);
        return registry;
    }
}
