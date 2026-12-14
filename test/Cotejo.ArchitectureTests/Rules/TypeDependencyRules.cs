using System.Collections.Concurrent;
using System.Reflection;
using ArchUnitNET.Domain;
using ArchUnitNET.Domain.Dependencies;
using ArchUnitNET.Fluent.Conditions;
using ArchUnitNET.Fluent.Syntax.Elements.Types;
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

        var architecture = ArchitectureOf(subject);
        var subjectName = subject.GetName().Name!;

        SubjectTypes(subject, inNamespace).Should()
            .FollowCustomCondition(
                type => Check(type, forbiddenAssemblies),
                $"not depend on types of [{forbiddenAssemblies}] (ADR-0004, assembly {subjectName})")
            .Check(architecture);
    }

    /// <summary>
    /// Fails when a type of <paramref name="subject"/> in <paramref name="inNamespace"/> (or below
    /// it) depends on a type whose namespace <paramref name="forbidden"/> forbids. Each violation
    /// names the source type, the target type and the target namespace. With
    /// <paramref name="requireTypes"/> set, an empty <paramref name="inNamespace"/> fails too, so a
    /// misspelt namespace cannot pass silently.
    /// </summary>
    public static void ShouldNotDependOnNamespaces(
        System.Reflection.Assembly subject,
        string inNamespace,
        NamespaceSet forbidden,
        string reason,
        bool requireTypes = true)
    {
        ArgumentNullException.ThrowIfNull(subject);
        ArgumentException.ThrowIfNullOrWhiteSpace(inNamespace);
        ArgumentNullException.ThrowIfNull(forbidden);

        var architecture = ArchitectureOf(subject);
        var rule = SubjectTypes(subject, inNamespace).Should()
            .FollowCustomCondition(
                type => CheckNamespaces(type, forbidden),
                $"not depend on namespaces {forbidden} ({reason}, assembly {subject.GetName().Name})");

        if (requireTypes)
        {
            rule.Check(architecture);
        }
        else
        {
            rule.WithoutRequiringPositiveResults().Check(architecture);
        }
    }

    /// <summary>
    /// Fails when a type of <paramref name="subject"/> (optionally only the types in
    /// <paramref name="inNamespace"/> or below it), other than <paramref name="allowedCaller"/> and
    /// its nested types, calls any overload of <paramref name="declaringType"/>.<paramref name="methodName"/>.
    /// </summary>
    public static void ShouldCallOnlyFrom(
        System.Reflection.Assembly subject,
        System.Type declaringType,
        string methodName,
        System.Type allowedCaller,
        string? inNamespace = null)
    {
        ArgumentNullException.ThrowIfNull(subject);
        ArgumentNullException.ThrowIfNull(declaringType);
        ArgumentException.ThrowIfNullOrWhiteSpace(methodName);
        ArgumentNullException.ThrowIfNull(allowedCaller);

        var architecture = ArchitectureOf(subject);
        var method = $"{declaringType.FullName}.{methodName}";

        SubjectTypes(subject, inNamespace)
            .And().FollowCustomPredicate(
                type => !IsOrIsNestedIn(type, allowedCaller.FullName!),
                $"are not {allowedCaller.FullName}")
            .Should()
            .FollowCustomCondition(
                type => CheckCalls(type, declaringType.FullName!, methodName),
                $"not call {method} (only {allowedCaller.FullName} may, assembly {subject.GetName().Name})")
            // No other type left to check is a pass; that the rule can see the call at all is
            // proven by the violation-proof tests.
            .WithoutRequiringPositiveResults()
            .Check(architecture);
    }

    /// <summary>
    /// Fails when a type of <paramref name="subject"/> (optionally only the types in <paramref name="inNamespace"/> or
    /// below it) that does not live in <paramref name="allowedNamespace"/> (or below it) calls any overload of one of
    /// <paramref name="declaringType"/>'s <paramref name="methodNames"/>.
    /// </summary>
    public static void ShouldCallOnlyFromNamespace(
        System.Reflection.Assembly subject,
        System.Type declaringType,
        IReadOnlyCollection<string> methodNames,
        string allowedNamespace,
        string? inNamespace = null)
    {
        ArgumentNullException.ThrowIfNull(subject);
        ArgumentNullException.ThrowIfNull(declaringType);
        ArgumentNullException.ThrowIfNull(methodNames);
        ArgumentException.ThrowIfNullOrWhiteSpace(allowedNamespace);

        var methods = string.Join(", ", methodNames);

        SubjectTypes(subject, inNamespace)
            .And().FollowCustomPredicate(
                type => !InNamespace(type, allowedNamespace),
                $"do not reside in namespace {allowedNamespace}")
            .Should()
            .FollowCustomCondition(
                type => CheckCalls(type, declaringType.FullName!, methodNames),
                $"not call {declaringType.FullName}.[{methods}] (only {allowedNamespace} may, assembly {subject.GetName().Name})")
            // No other type left to check is a pass; the violation-proof tests show the rule sees the calls.
            .WithoutRequiringPositiveResults()
            .Check(ArchitectureOf(subject));
    }

    /// <summary>
    /// Fails when a type of <paramref name="subject"/> (optionally only the types in
    /// <paramref name="inNamespace"/> or below it) depends on a type for which
    /// <paramref name="violation"/> returns a description. <paramref name="violation"/> receives the
    /// source type and the dependency target and returns null when the dependency is allowed.
    /// </summary>
    public static void ShouldNotDependOnTypes(
        System.Reflection.Assembly subject,
        Func<IType, IType, string?> violation,
        string description,
        string? inNamespace = null)
    {
        ArgumentNullException.ThrowIfNull(subject);
        ArgumentNullException.ThrowIfNull(violation);
        ArgumentException.ThrowIfNullOrWhiteSpace(description);

        SubjectTypes(subject, inNamespace).Should()
            .FollowCustomCondition(
                type => CheckTypes(type, violation),
                $"{description} (assembly {subject.GetName().Name})")
            // No type left to check is a pass; that the rule fails on a violation is proven by the
            // violation-proof tests.
            .WithoutRequiringPositiveResults()
            .Check(ArchitectureOf(subject));
    }

    /// <summary>
    /// Fails when a type of <paramref name="subject"/> in <paramref name="inNamespace"/> (or below it) calls a member for
    /// which <paramref name="forbidden"/> returns <see langword="true"/> (given the declaring type's full name and the
    /// member name, e.g. <c>Remove(...)</c>).
    /// </summary>
    public static void ShouldNotCallMembers(
        System.Reflection.Assembly subject,
        Func<string, string, bool> forbidden,
        string description,
        string inNamespace)
    {
        ArgumentNullException.ThrowIfNull(subject);
        ArgumentNullException.ThrowIfNull(forbidden);
        ArgumentException.ThrowIfNullOrWhiteSpace(description);
        ArgumentException.ThrowIfNullOrWhiteSpace(inNamespace);

        SubjectTypes(subject, inNamespace).Should()
            .FollowCustomCondition(
                type =>
                {
                    var offending = type.Dependencies
                        .OfType<MethodCallDependency>()
                        .Select(dependency => dependency.TargetMember)
                        .Where(member => forbidden(member.DeclaringType.FullName, member.Name))
                        .Select(member => member.FullName)
                        .Distinct()
                        .Order(StringComparer.Ordinal)
                        .ToList();
                    return new ConditionResult(type, offending.Count == 0, $"calls {string.Join(", ", offending)}");
                },
                $"{description} (assembly {subject.GetName().Name})")
            .WithoutRequiringPositiveResults()
            .Check(ArchitectureOf(subject));
    }

    private static ConditionResult CheckTypes(IType type, Func<IType, IType, string?> violation)
    {
        var offending = type.Dependencies
            .Select(dependency => violation(type, dependency.Target))
            .OfType<string>()
            .Distinct()
            .Order(StringComparer.Ordinal)
            .ToList();

        return new ConditionResult(type, offending.Count == 0, $"depends on {string.Join(", ", offending)}");
    }

    private static ConditionResult CheckCalls(IType type, string declaringType, IReadOnlyCollection<string> methodNames)
    {
        var offending = type.Dependencies
            .OfType<MethodCallDependency>()
            .Select(dependency => dependency.TargetMember)
            .Where(member => member.DeclaringType.FullName == declaringType
                && methodNames.Any(name => member.Name.StartsWith(name + "(", StringComparison.Ordinal)))
            .Select(member => member.FullName)
            .Distinct()
            .Order(StringComparer.Ordinal)
            .ToList();

        return new ConditionResult(type, offending.Count == 0, $"calls {string.Join(", ", offending)}");
    }

    private static ConditionResult CheckCalls(IType type, string declaringType, string methodName)
    {
        var offending = type.Dependencies
            .OfType<MethodCallDependency>()
            .Select(dependency => dependency.TargetMember)
            .Where(member => member.DeclaringType.FullName == declaringType
                && member.Name.StartsWith(methodName + "(", StringComparison.Ordinal))
            .Select(member => member.FullName)
            .Distinct()
            .Order(StringComparer.Ordinal)
            .ToList();

        return new ConditionResult(type, offending.Count == 0, $"calls {string.Join(", ", offending)}");
    }

    // Compiler-generated closures and local functions are nested types of the allowed caller.
    private static bool IsOrIsNestedIn(IType type, string allowed) =>
        type.FullName == allowed
        || type.FullName.StartsWith(allowed + "+", StringComparison.Ordinal)
        || type.FullName.StartsWith(allowed + "/", StringComparison.Ordinal);

    private static ConditionResult CheckNamespaces(IType type, NamespaceSet forbidden)
    {
        var offending = type.Dependencies
            .Select(dependency => dependency.Target)
            .Where(target => forbidden.Forbids(target.Namespace.FullName))
            .Select(target => $"{target.FullName} (in namespace {target.Namespace.FullName})")
            .Distinct()
            .Order(StringComparer.Ordinal)
            .ToList();

        return new ConditionResult(type, offending.Count == 0, $"depends on {string.Join(", ", offending)}");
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

    private static Architecture ArchitectureOf(System.Reflection.Assembly subject) =>
        Architectures
            .GetOrAdd(subject, assembly => new Lazy<Architecture>(() => Load(assembly)))
            .Value;

    private static GivenTypesConjunction SubjectTypes(System.Reflection.Assembly subject, string? inNamespace)
    {
        var subjectTypes = Types().That().ResideInAssembly(subject);

        return inNamespace is null
            ? subjectTypes
            : subjectTypes.And().FollowCustomPredicate(
                type => InNamespace(type, inNamespace),
                $"reside in namespace {inNamespace}");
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
