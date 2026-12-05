using Mediator;

namespace Cotejo.ArchitectureTests.Rules;

/// <summary>
/// ADR-0006 section 5: no type of module A sends a Mediator request defined by module B or uses
/// module B's Mediator handlers. Across modules only integration events travel.
/// </summary>
public static class MediatorTrafficRules
{
    private static readonly System.Reflection.Assembly MediatorAssembly = typeof(IMessage).Assembly;

    /// <summary>
    /// Fails when a type in a module namespace of <paramref name="boundaries"/> in
    /// <paramref name="subject"/> (optionally only the types in <paramref name="inNamespace"/> or
    /// below it) depends on a Mediator type of another module, in a signature or only inside a method
    /// body (e.g. <c>ISender.Send(new OtherModuleQuery(...))</c>). A Mediator type is any type that
    /// implements an interface of the Mediator abstractions (requests, commands, queries,
    /// notifications, their handlers, pipeline behaviours); its module is read from its namespace,
    /// so a request hidden in another module's <c>IntegrationEvents</c> namespace is still caught.
    /// The Mediator types are looked up in <paramref name="subject"/> and
    /// <paramref name="declaringAssemblies"/>.
    /// </summary>
    public static void ShouldNotReferenceOtherModulesMediatorTypes(
        System.Reflection.Assembly subject,
        IEnumerable<System.Reflection.Assembly> declaringAssemblies,
        ModuleBoundaries boundaries,
        string? inNamespace = null)
    {
        ArgumentNullException.ThrowIfNull(subject);
        ArgumentNullException.ThrowIfNull(declaringAssemblies);
        ArgumentNullException.ThrowIfNull(boundaries);

        var mediatorTypeModules = declaringAssemblies.Append(subject).Distinct()
            .SelectMany(assembly => assembly.GetTypes())
            .Where(IsMediatorType)
            .Select(type => (type.FullName, Module: boundaries.ModuleOf(type.Namespace)))
            .Where(entry => entry.FullName is not null && entry.Module is not null)
            .DistinctBy(entry => entry.FullName)
            .ToDictionary(entry => entry.FullName!, entry => entry.Module!, StringComparer.Ordinal);

        TypeDependencyRules.ShouldNotDependOnTypes(
            subject,
            (source, target) =>
            {
                var sourceModule = boundaries.ModuleOf(source.Namespace.FullName);
                if (sourceModule is null
                    || !mediatorTypeModules.TryGetValue(ReflectionName(target.FullName), out var targetModule)
                    || targetModule == sourceModule)
                {
                    return null;
                }

                return $"{ReflectionName(target.FullName)} (Mediator type of module {targetModule}, "
                    + $"used from module {sourceModule})";
            },
            "not send or reference a Mediator request or handler of another module (ADR-0006 section 5: "
                + "across modules only integration events travel)",
            inNamespace);
    }

    /// <summary>True when <paramref name="type"/> implements any Mediator abstraction interface.</summary>
    public static bool IsMediatorType(Type type)
    {
        ArgumentNullException.ThrowIfNull(type);

        return type.GetInterfaces().Any(implemented => implemented.Assembly == MediatorAssembly);
    }

    // ArchUnitNET may write nested types with '/' (IL style); reflection uses '+'.
    private static string ReflectionName(string fullName) => fullName.Replace('/', '+');
}
