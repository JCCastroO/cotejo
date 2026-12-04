using System.Diagnostics.CodeAnalysis;
using System.Text.Json;
using System.Text.Json.Serialization.Metadata;
using System.Text.RegularExpressions;
using Cotejo.Domain.Results;

namespace Cotejo.Application.Abstractions.Messaging;

/// <summary>
/// Maps stable integration-event names to CLR types and back, and serializes payloads with one shared
/// <see cref="SerializerOptions"/> (ADR-0008 sections 1 and 8). The outbox stores the name in its
/// <c>type</c> column, so renaming or moving an event record does not break pending rows.
/// </summary>
/// <remarks>
/// <para>
/// Modules register their events from their registration method with
/// <see cref="IntegrationEventServiceCollectionExtensions.AddIntegrationEvent{TEvent}"/>; tests may
/// create their own instance and register test-only events. Registration rules (a violation throws,
/// so startup fails):
/// </para>
/// <list type="bullet">
///   <item>the name matches <c>^[a-z]+\.[a-z0-9-]+\.v[1-9][0-9]*$</c> (<c>&lt;module&gt;.&lt;event-kebab&gt;.v&lt;N&gt;</c>);</item>
///   <item>the event lives in <c>Cotejo.Application.&lt;Module&gt;.IntegrationEvents</c> and the name's
///   module prefix is that module in lower case;</item>
///   <item>a name is registered once;</item>
///   <item>a CLR type is registered under one name only (a breaking change gets a new type and name).</item>
/// </list>
/// <para>Registration is not thread-safe; it happens once at startup, before any lookup.</para>
/// </remarks>
public sealed partial class IntegrationEventRegistry
{
    /// <summary>The <c>ErrorCode</c> of a deserialization whose name is not registered.</summary>
    public const string UnknownTypeCode = "IntegrationEvents.UnknownType";

    /// <summary>The <c>ErrorCode</c> of a payload that cannot be deserialized into its registered type.</summary>
    public const string InvalidPayloadCode = "IntegrationEvents.InvalidPayload";

    private const string NameFormat = "<module>.<event-kebab>.v<N>";

    private readonly Dictionary<string, Type> _typesByName = new(StringComparer.Ordinal);
    private readonly Dictionary<Type, string> _namesByType = [];

    /// <summary>
    /// The single <see cref="JsonSerializerOptions"/> used for every integration-event payload:
    /// web defaults (camelCase), required constructor parameters and nullable annotations enforced,
    /// unknown members ignored, every <see cref="DateTimeOffset"/> written and read in UTC. Read-only.
    /// </summary>
    public static JsonSerializerOptions SerializerOptions { get; } = CreateSerializerOptions();

    /// <summary>Registers <typeparamref name="TEvent"/> under <paramref name="name"/>.</summary>
    /// <exception cref="ArgumentNullException"><paramref name="name"/> is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentException">The name is malformed or its module prefix is not the event's module.</exception>
    /// <exception cref="InvalidOperationException">The name or the type is already registered.</exception>
    public void Register<TEvent>(string name)
        where TEvent : class, IIntegrationEvent =>
        Register(typeof(TEvent), name);

    /// <summary>Registers <paramref name="eventType"/> under <paramref name="name"/>.</summary>
    /// <exception cref="ArgumentNullException">An argument is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentException">
    /// The type is not a concrete <see cref="IIntegrationEvent"/>, the name is malformed, or its
    /// module prefix is not the event's module.
    /// </exception>
    /// <exception cref="InvalidOperationException">The name or the type is already registered.</exception>
    public void Register(Type eventType, string name)
    {
        ArgumentNullException.ThrowIfNull(eventType);
        ArgumentNullException.ThrowIfNull(name);

        if (!typeof(IIntegrationEvent).IsAssignableFrom(eventType) || eventType.IsAbstract || eventType.IsInterface
            || eventType.ContainsGenericParameters)
        {
            throw new ArgumentException(
                $"{eventType.FullName} is not a concrete type implementing {nameof(IIntegrationEvent)}.",
                nameof(eventType));
        }

        var match = NamePattern().Match(name);
        if (!match.Success)
        {
            throw new ArgumentException(
                $"Integration event name '{name}' of {eventType.Name} must follow {NameFormat} "
                + "and match ^[a-z]+\\.[a-z0-9-]+\\.v[1-9][0-9]*$ (ADR-0008 section 8).",
                nameof(name));
        }

        var owningModule = OwningModule(eventType);
        var prefix = match.Groups["module"].Value;
        if (!string.Equals(prefix, owningModule, StringComparison.Ordinal))
        {
            throw new ArgumentException(
                $"Integration event name '{name}' must start with '{owningModule}', the module that owns "
                + $"{eventType.Name} ({eventType.Namespace}).",
                nameof(name));
        }

        if (_typesByName.TryGetValue(name, out var existingType))
        {
            throw new InvalidOperationException(
                $"Integration event name '{name}' is already registered for {existingType.FullName}; "
                + $"it cannot also name {eventType.FullName}.");
        }

        if (_namesByType.TryGetValue(eventType, out var existingName))
        {
            throw new InvalidOperationException(
                $"{eventType.FullName} is already registered as '{existingName}'; one type has one name. "
                + "A breaking change gets a new type and a new name (ADR-0008 section 8).");
        }

        _typesByName.Add(name, eventType);
        _namesByType.Add(eventType, name);
    }

    /// <summary>Finds the CLR type registered under <paramref name="name"/>.</summary>
    public bool TryGetType(string name, [NotNullWhen(true)] out Type? eventType)
    {
        ArgumentNullException.ThrowIfNull(name);
        return _typesByName.TryGetValue(name, out eventType);
    }

    /// <summary>Finds the name <paramref name="eventType"/> is registered under.</summary>
    public bool TryGetName(Type eventType, [NotNullWhen(true)] out string? name)
    {
        ArgumentNullException.ThrowIfNull(eventType);
        return _namesByType.TryGetValue(eventType, out name);
    }

    /// <summary>Serializes <paramref name="integrationEvent"/> into its registered name and JSON payload.</summary>
    /// <exception cref="InvalidOperationException">
    /// The event's type is not registered: a programming error, so it fails fast instead of writing a
    /// row no consumer could read.
    /// </exception>
    public SerializedIntegrationEvent Serialize(IIntegrationEvent integrationEvent)
    {
        ArgumentNullException.ThrowIfNull(integrationEvent);

        var eventType = integrationEvent.GetType();
        if (!_namesByType.TryGetValue(eventType, out var name))
        {
            throw new InvalidOperationException(
                $"{eventType.FullName} is not registered as an integration event. Register it from its "
                + "module registration method with AddIntegrationEvent.");
        }

        return new SerializedIntegrationEvent(name, JsonSerializer.Serialize(integrationEvent, eventType, SerializerOptions));
    }

    /// <summary>
    /// Deserializes a stored payload into the type registered under <paramref name="name"/>. Never
    /// throws for bad input: an unknown name or an undeserializable payload is a failed result of
    /// kind <see cref="ErrorKind.Unexpected"/>.
    /// </summary>
    public Result<IIntegrationEvent> Deserialize(string name, string payload)
    {
        ArgumentNullException.ThrowIfNull(name);
        ArgumentNullException.ThrowIfNull(payload);

        if (!_typesByName.TryGetValue(name, out var eventType))
        {
            return Error.Unexpected(UnknownTypeCode, $"No integration event is registered under '{name}'.");
        }

        try
        {
            if (JsonSerializer.Deserialize(payload, eventType, SerializerOptions) is IIntegrationEvent integrationEvent)
            {
                return Result<IIntegrationEvent>.Success(integrationEvent);
            }

            return InvalidPayload(name, "the payload is null");
        }
        catch (Exception exception) when (exception is JsonException or NotSupportedException or FormatException)
        {
            return InvalidPayload(name, exception.Message);
        }
    }

    private static Error InvalidPayload(string name, string reason) =>
        Error.Unexpected(InvalidPayloadCode, $"The payload of integration event '{name}' cannot be deserialized: {reason}");

    private static string OwningModule(Type eventType)
    {
        var match = EventNamespacePattern().Match(eventType.Namespace ?? string.Empty);
        if (!match.Success)
        {
            throw new ArgumentException(
                $"{eventType.FullName} must live in Cotejo.Application.<Module>.IntegrationEvents, the "
                + "namespace that names its owning module (ADR-0006 section 3).",
                nameof(eventType));
        }

        return match.Groups["module"].Value.ToLowerInvariant();
    }

    private static JsonSerializerOptions CreateSerializerOptions()
    {
        var options = new JsonSerializerOptions(JsonSerializerDefaults.Web)
        {
            RespectNullableAnnotations = true,
            RespectRequiredConstructorParameters = true,
            TypeInfoResolver = new DefaultJsonTypeInfoResolver(),
        };
        options.Converters.Add(new UtcDateTimeOffsetConverter());
        options.MakeReadOnly();
        return options;
    }

    // \z instead of $: in .NET, $ also matches before a trailing newline.
    [GeneratedRegex(@"\A(?<module>[a-z]+)\.[a-z0-9-]+\.v[1-9][0-9]*\z", RegexOptions.CultureInvariant)]
    private static partial Regex NamePattern();

    [GeneratedRegex(@"\ACotejo\.Application\.(?<module>[A-Za-z]+)\.IntegrationEvents\z", RegexOptions.CultureInvariant)]
    private static partial Regex EventNamespacePattern();
}
