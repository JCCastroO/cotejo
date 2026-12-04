using System.Reflection;
using Cotejo.Domain.Abstractions;
using Mediator;

namespace Cotejo.ArchitectureTests.Rules;

/// <summary>
/// ADR-0006 section 5: a Mediator notification handler only handles domain events of its own
/// module. Read from the handler's closed <see cref="INotificationHandler{TNotification}"/>
/// interfaces (a type signature, so reflection sees it; no method body is involved).
/// </summary>
public static class NotificationHandlerRules
{
    /// <summary>
    /// Fails when a handler in a module namespace of <paramref name="boundaries"/> (optionally only
    /// the types in <paramref name="inNamespace"/> or below it) implements
    /// <see cref="INotificationHandler{TNotification}"/> for a notification that is, or wraps, an
    /// <see cref="IDomainEvent"/> declared in another module. A notification wraps a domain event
    /// through a generic argument (<c>DomainEventNotification&lt;TEvent&gt;</c>) or a public
    /// property or field.
    /// </summary>
    public static void ShouldHandleOnlyOwnModuleDomainEvents(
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
            var handlerModule = boundaries.ModuleOf(handler.Namespace);
            if (handlerModule is null)
            {
                continue;
            }

            foreach (var notification in HandledNotifications(handler))
            {
                foreach (var domainEvent in WrappedDomainEvents(notification))
                {
                    var eventModule = boundaries.ModuleOf(domainEvent.Namespace);
                    if (eventModule is not null && eventModule != handlerModule)
                    {
                        offending.Add(
                            $"{handler.FullName} (module {handlerModule}) handles {notification} wrapping "
                            + $"{domainEvent.FullName} (module {eventModule}, namespace {domainEvent.Namespace})");
                    }
                }
            }
        }

        offending.Should().BeEmpty(
            "ADR-0006 section 5 allows a notification handler to handle only domain events of its own "
            + "module (across modules only integration events travel), but [{0}]",
            string.Join("; ", offending));
    }

    private static IEnumerable<Type> HandledNotifications(Type handler) =>
        handler.GetInterfaces()
            .Where(type => type.IsGenericType && type.GetGenericTypeDefinition() == typeof(INotificationHandler<>))
            .Select(type => type.GetGenericArguments()[0])
            .Where(type => !type.ContainsGenericParameters);

    private static IEnumerable<Type> WrappedDomainEvents(Type notification)
    {
        var members = notification
            .GetProperties(BindingFlags.Public | BindingFlags.Instance).Select(property => property.PropertyType)
            .Concat(notification.GetFields(BindingFlags.Public | BindingFlags.Instance).Select(field => field.FieldType));

        return DomainEventsIn(notification).Concat(members.SelectMany(DomainEventsIn)).Distinct();
    }

    // The type itself if it is a domain event, plus any domain event among its generic arguments
    // and array element types, at any depth.
    private static IEnumerable<Type> DomainEventsIn(Type type)
    {
        if (type.IsArray)
        {
            return DomainEventsIn(type.GetElementType()!);
        }

        var own = !type.IsGenericParameter && typeof(IDomainEvent).IsAssignableFrom(type) ? [type] : Array.Empty<Type>();

        return type.IsGenericType
            ? own.Concat(type.GetGenericArguments().SelectMany(DomainEventsIn))
            : own;
    }
}
