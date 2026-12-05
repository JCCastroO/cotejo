namespace Cotejo.Application.Abstractions.Messaging;

/// <summary>
/// Records, per integration-event type, the concrete <see cref="IIntegrationEventHandler{TEvent}"/>
/// types registered with
/// <see cref="IntegrationEventServiceCollectionExtensions.AddIntegrationEventHandler{TEvent, THandler}"/>,
/// in registration order. The <see cref="IntegrationEventDispatcher"/> reads it to resolve exactly one
/// handler per DI scope, by its concrete type, without constructing the other handlers.
/// </summary>
/// <remarks>
/// This registry is the only source of handlers for the dispatcher: a handler registered only as
/// <c>IIntegrationEventHandler&lt;TEvent&gt;</c> through plain DI is not dispatched. Registration is not
/// thread-safe; it happens once at startup, before any lookup.
/// </remarks>
public sealed class IntegrationEventHandlerRegistry
{
    private readonly Dictionary<Type, List<Type>> _handlerTypesByEvent = [];

    /// <summary>Registers <typeparamref name="THandler"/> as a handler of <typeparamref name="TEvent"/>.</summary>
    /// <exception cref="InvalidOperationException">The handler is already registered for the event.</exception>
    public void Register<TEvent, THandler>()
        where TEvent : IIntegrationEvent
        where THandler : class, IIntegrationEventHandler<TEvent>
    {
        if (!_handlerTypesByEvent.TryGetValue(typeof(TEvent), out var handlerTypes))
        {
            handlerTypes = [];
            _handlerTypesByEvent.Add(typeof(TEvent), handlerTypes);
        }

        if (handlerTypes.Contains(typeof(THandler)))
        {
            throw new InvalidOperationException(
                $"{typeof(THandler).FullName} is already registered as a handler of {typeof(TEvent).FullName}; "
                + "it would receive every event twice.");
        }

        handlerTypes.Add(typeof(THandler));
    }

    /// <summary>The concrete handler types of <paramref name="eventType"/>, in registration order; empty when none.</summary>
    public IReadOnlyList<Type> GetHandlerTypes(Type eventType)
    {
        ArgumentNullException.ThrowIfNull(eventType);
        return _handlerTypesByEvent.TryGetValue(eventType, out var handlerTypes) ? handlerTypes.AsReadOnly() : [];
    }
}
