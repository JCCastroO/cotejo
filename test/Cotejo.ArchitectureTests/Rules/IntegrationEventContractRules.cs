using System.Reflection;
using Cotejo.Application.Abstractions.Messaging;

namespace Cotejo.ArchitectureTests.Rules;

/// <summary>
/// ADR-0006 section 3 and ADR-0008: an integration event is a module's public contract. It is a
/// sealed record in <c>&lt;Module&gt;.IntegrationEvents</c> whose members never expose Domain types.
/// Read with reflection (type shapes and public member types; no method body is involved).
/// </summary>
public static class IntegrationEventContractRules
{
    private static readonly Type[] ScalarTypes =
        [typeof(string), typeof(decimal), typeof(Guid), typeof(DateTimeOffset)];

    /// <summary>
    /// Fails when a type of <paramref name="subject"/> (optionally only the types in
    /// <paramref name="inNamespace"/> or below it) implements <see cref="IIntegrationEvent"/> and
    /// <list type="bullet">
    /// <item>is not a sealed record class, or</item>
    /// <item>is not in the <c>IntegrationEvents</c> namespace of a module of <paramref name="boundaries"/>, or</item>
    /// <item>has a public instance property or field whose type is not allowed.</item>
    /// </list>
    /// Allowed member types: C# primitive types (<c>string</c> and <c>decimal</c> included),
    /// <see cref="Guid"/>, <see cref="DateTimeOffset"/>, enums declared outside the modules or in an
    /// <c>IntegrationEvents</c> namespace, contract types (sealed records in an
    /// <c>IntegrationEvents</c> namespace, checked by the same rules), and nullable, array or
    /// <see cref="IReadOnlyList{T}"/> forms of those. Anything else, Domain aggregates, entities and
    /// enums included, fails.
    /// </summary>
    public static void ShouldBeSealedContractRecords(
        System.Reflection.Assembly subject,
        ModuleBoundaries boundaries,
        string? inNamespace = null)
    {
        ArgumentNullException.ThrowIfNull(subject);
        ArgumentNullException.ThrowIfNull(boundaries);

        var offending = new List<string>();
        var checkedContracts = new HashSet<Type>();

        foreach (var integrationEvent in subject.GetTypes()
                     .Where(type => type != typeof(IIntegrationEvent) && typeof(IIntegrationEvent).IsAssignableFrom(type))
                     .Where(type => inNamespace is null || NamespaceSet.Contains(inNamespace, type.Namespace))
                     .OrderBy(type => type.FullName, StringComparer.Ordinal))
        {
            if (boundaries.IntegrationEventsModuleOf(integrationEvent.Namespace) is null)
            {
                offending.Add(
                    $"{integrationEvent.FullName} is in namespace {integrationEvent.Namespace}, "
                    + "not in a module IntegrationEvents namespace");
            }

            CheckContract(integrationEvent, boundaries, checkedContracts, offending);
        }

        offending.Should().BeEmpty(
            "ADR-0006 section 3 and ADR-0008 require every integration event to be a sealed record in its "
            + "module's IntegrationEvents namespace whose members are primitives, Guid, DateTimeOffset, enums "
            + "or contract types, never Domain types, but [{0}]",
            string.Join("; ", offending));
    }

    private static void CheckContract(
        Type contract,
        ModuleBoundaries boundaries,
        HashSet<Type> checkedContracts,
        List<string> offending)
    {
        if (!checkedContracts.Add(contract))
        {
            return;
        }

        if (!IsSealedRecord(contract))
        {
            offending.Add($"{contract.FullName} is not a sealed record");
        }

        var members = contract.GetProperties(BindingFlags.Public | BindingFlags.Instance)
            .Select(property => (property.Name, Type: property.PropertyType))
            .Concat(contract.GetFields(BindingFlags.Public | BindingFlags.Instance)
                .Select(field => (field.Name, Type: field.FieldType)));

        foreach (var (name, type) in members)
        {
            var element = ElementType(type);
            if (IsScalar(element, boundaries))
            {
                continue;
            }

            if (boundaries.IntegrationEventsModuleOf(element.Namespace) is not null && !element.IsEnum)
            {
                CheckContract(element, boundaries, checkedContracts, offending);
                continue;
            }

            offending.Add(
                $"{contract.FullName}.{name} is {element.FullName}, not a primitive, Guid, DateTimeOffset, "
                + "contract enum or contract type");
        }
    }

    // Unwraps Nullable<T>, T[] and IReadOnlyList<T> to T.
    private static Type ElementType(Type type)
    {
        if (Nullable.GetUnderlyingType(type) is { } underlying)
        {
            return ElementType(underlying);
        }

        if (type.IsArray)
        {
            return ElementType(type.GetElementType()!);
        }

        if (type.IsGenericType && type.GetGenericTypeDefinition() == typeof(IReadOnlyList<>))
        {
            return ElementType(type.GetGenericArguments()[0]);
        }

        return type;
    }

    private static bool IsScalar(Type type, ModuleBoundaries boundaries) =>
        type.IsPrimitive
        || ScalarTypes.Contains(type)
        || (type.IsEnum
            && (boundaries.ModuleOf(type.Namespace) is null
                || boundaries.IntegrationEventsModuleOf(type.Namespace) is not null));

    // The compiler gives every record class a "<Clone>$" method; no hand-written class can declare it.
    private static bool IsSealedRecord(Type type) =>
        type.IsClass
        && type.IsSealed
        && type.GetMethod("<Clone>$", BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance) is not null;
}
