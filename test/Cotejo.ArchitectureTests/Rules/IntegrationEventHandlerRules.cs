using Cotejo.Application.Abstractions.Messaging;

namespace Cotejo.ArchitectureTests.Rules;

/// <summary>
/// ADR-0006 sections 4 and 5, ADR-0008 section 1: an <see cref="IIntegrationEventHandler{TEvent}"/>
/// lives in the consumer module and handles only integration events of producers in that module's
/// matrix row. Read from the handler's closed interfaces (a type signature, so reflection sees it).
/// </summary>
public static class IntegrationEventHandlerRules
{
    /// <summary>
    /// Fails when a type of <paramref name="subject"/> (optionally only the types in
    /// <paramref name="inNamespace"/> or below it) implements
    /// <see cref="IIntegrationEventHandler{TEvent}"/> and
    /// <list type="bullet">
    /// <item>is not in a module slice of the integration-events layer (e.g. <c>Cotejo.Application.&lt;Module&gt;</c>), or</item>
    /// <item>is in that module's <c>IntegrationEvents</c> namespace (the public surface, not the module), or</item>
    /// <item>handles an event that is not in a module's <c>IntegrationEvents</c> namespace, or</item>
    /// <item>handles an event of a producer missing from the consumer's matrix row (its own module included).</item>
    /// </list>
    /// </summary>
    public static void ShouldHandleOnlyMatrixEventsFromConsumerModule(
        System.Reflection.Assembly subject,
        ModuleBoundaries boundaries,
        string? inNamespace = null)
    {
        ArgumentNullException.ThrowIfNull(subject);
        ArgumentNullException.ThrowIfNull(boundaries);

        var offending = new List<string>();

        foreach (var handler in subject.GetTypes()
                     .Where(type => inNamespace is null || NamespaceSet.Contains(inNamespace, type.Namespace))
                     .OrderBy(type => type.FullName, StringComparer.Ordinal))
        {
            var handledEvents = HandledEvents(handler).ToList();
            if (handledEvents.Count == 0)
            {
                continue;
            }

            var consumer = boundaries.IntegrationEventsLayerModuleOf(handler.Namespace);
            if (consumer is null)
            {
                offending.Add($"{handler.FullName} is not in a consumer module (namespace {handler.Namespace})");
                continue;
            }

            if (boundaries.IntegrationEventsModuleOf(handler.Namespace) is not null)
            {
                offending.Add(
                    $"{handler.FullName} is in the IntegrationEvents namespace {handler.Namespace}, not in "
                    + $"module {consumer} itself");
            }

            foreach (var integrationEvent in handledEvents)
            {
                var producer = boundaries.IntegrationEventsModuleOf(integrationEvent.Namespace);
                if (producer is null)
                {
                    offending.Add(
                        $"{handler.FullName} (module {consumer}) handles {integrationEvent.FullName}, which is not "
                        + "in a module IntegrationEvents namespace");
                }
                else if (!boundaries.ProducersFor(consumer).Contains(producer) || producer == consumer)
                {
                    offending.Add(
                        $"{handler.FullName} (module {consumer}) handles {integrationEvent.FullName} of module "
                        + $"{producer}, but {consumer} <- {producer} is not in the ADR-0006 matrix");
                }
            }
        }

        offending.Should().BeEmpty(
            "ADR-0006 and ADR-0008 require an integration event handler to live in its consumer module and "
            + "handle only events of producers in that module's matrix row, but [{0}]",
            string.Join("; ", offending));
    }

    // The closed event types of the handler's IIntegrationEventHandler<TEvent> interfaces; an open
    // generic base handler has none of its own (its closed subclasses are checked instead).
    private static IEnumerable<Type> HandledEvents(Type handler) =>
        handler.GetInterfaces()
            .Where(type => type.IsGenericType && type.GetGenericTypeDefinition() == typeof(IIntegrationEventHandler<>))
            .Select(type => type.GetGenericArguments()[0])
            .Where(type => !type.ContainsGenericParameters);
}
