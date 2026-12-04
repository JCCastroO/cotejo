using System.Collections.Concurrent;
using System.Reflection;
using ArchUnitNET.Domain;
using ArchUnitNET.Fluent.Conditions;
using ArchUnitNET.Loader;
using ArchUnitNET.xUnit;
using static ArchUnitNET.Fluent.ArchRuleDefinition;
using ArchAssembly = ArchUnitNET.Domain.Assembly;

namespace Cotejo.ArchitectureTests.Rules;

/// <summary>
/// Type-level rules on compiled assemblies (ArchUnitNET, ADR-0007). They read IL, so they see
/// dependencies in signatures, fields, base types and method bodies.
/// </summary>
public static class TypeDependencyRules
{
    private static readonly ConcurrentDictionary<System.Reflection.Assembly, Lazy<Architecture>> Architectures = new();

    /// <summary>
    /// Fails when a type of <paramref name="subject"/> (optionally only the types in
    /// <paramref name="inNamespace"/> or below it) depends on a type defined in an assembly whose
    /// name matches <paramref name="forbiddenAssemblies"/>. The forbidden assemblies do not have
    /// to be loaded: the dependency target carries its assembly name.
    /// </summary>
    public static void ShouldNotDependOnAssemblies(
        System.Reflection.Assembly subject,
        NamePatterns forbiddenAssemblies,
        string? inNamespace = null)
    {
        ArgumentNullException.ThrowIfNull(subject);
        ArgumentNullException.ThrowIfNull(forbiddenAssemblies);

        var architecture = Architectures
            .GetOrAdd(subject, assembly => new Lazy<Architecture>(() => Load(assembly)))
            .Value;

        var subjectName = subject.GetName().Name!;
        var subjectTypes = Types().That().ResideInAssembly(subject);
        var types = inNamespace is null
            ? subjectTypes
            : subjectTypes.And().FollowCustomPredicate(
                type => InNamespace(type, inNamespace),
                $"reside in namespace {inNamespace}");

        types.Should()
            .FollowCustomCondition(
                type => Check(type, forbiddenAssemblies),
                $"not depend on types of [{forbiddenAssemblies}] (ADR-0004, assembly {subjectName})")
            .Check(architecture);
    }

    private static ConditionResult Check(IType type, NamePatterns forbiddenAssemblies)
    {
        var offending = type.Dependencies
            .Select(dependency => dependency.Target)
            .Where(target => forbiddenAssemblies.Matches(SimpleName(target.Assembly)))
            .Select(target => $"{target.FullName} ({SimpleName(target.Assembly)})")
            .Distinct()
            .Order(StringComparer.Ordinal)
            .ToList();

        return new ConditionResult(
            type,
            offending.Count == 0,
            $"depends on {string.Join(", ", offending)}");
    }

    private static bool InNamespace(IType type, string ns)
    {
        var typeNamespace = type.Namespace.FullName;

        return typeNamespace == ns || typeNamespace.StartsWith(ns + ".", StringComparison.Ordinal);
    }

    private static Architecture Load(System.Reflection.Assembly assembly) =>
        new ArchLoader().LoadAssemblies(assembly).Build();

    // ArchUnitNET keeps the display name of unloaded assemblies ("Cotejo.Data, Version=...");
    // the rules compare simple names.
    private static string SimpleName(ArchAssembly assembly) => new AssemblyName(assembly.Name).Name!;
}
