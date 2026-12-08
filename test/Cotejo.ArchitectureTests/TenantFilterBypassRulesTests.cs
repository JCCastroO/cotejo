using System.Reflection;
using Cotejo.ArchitectureTests.Fixtures.ForbiddenIgnoreQueryFilters;
using Cotejo.ArchitectureTests.Rules;
using Cotejo.Data.MultiTenancy;
using Cotejo.Domain.Abstractions;
using Microsoft.EntityFrameworkCore;

namespace Cotejo.ArchitectureTests;

/// <summary>
/// Issue #125, ADR-0012 section 6: <c>IgnoreQueryFilters</c> is called only by <see cref="TenantFilterBypass"/>, the one
/// explicit bypass API of the tenant query filter.
/// </summary>
public class TenantFilterBypassRulesTests
{
    private static readonly string[] InspectedProjects =
    [
        LayerGraph.Domain,
        LayerGraph.Application,
        LayerGraph.Data,
        LayerGraph.Cache,
        LayerGraph.Transport,
        LayerGraph.Identity,
        LayerGraph.ServiceDefaults,
        LayerGraph.Api,
    ];

    public static TheoryData<string> InspectedSourceProjects => new(InspectedProjects);

    [Fact]
    public void Inspected_projects_are_every_source_project_except_AppHost() =>
        InspectedProjects.Should().BeEquivalentTo(
            RepositoryLayout.SourceProjects.Keys.Where(name => name != LayerGraph.AppHost),
            "a new src/ project must be added to the IgnoreQueryFilters rule (AppHost is not referenced)");

    [Theory]
    [MemberData(nameof(InspectedSourceProjects))]
    public void Only_TenantFilterBypass_calls_IgnoreQueryFilters(string project) =>
        TypeDependencyRules.ShouldCallOnlyFrom(
            Assembly.Load(new AssemblyName(project)),
            typeof(EntityFrameworkQueryableExtensions),
            nameof(EntityFrameworkQueryableExtensions.IgnoreQueryFilters),
            typeof(TenantFilterBypass));

    [Fact]
    public void TenantFilterBypass_does_call_IgnoreQueryFilters()
    {
        // Guards the rule above against silently matching nothing.
        var act = () => TypeDependencyRules.ShouldCallOnlyFrom(
            typeof(TenantFilterBypass).Assembly,
            typeof(EntityFrameworkQueryableExtensions),
            nameof(EntityFrameworkQueryableExtensions.IgnoreQueryFilters),
            allowedCaller: typeof(EntityId));

        act.Should().Throw<Exception>().Which.Message.Should().Contain(typeof(TenantFilterBypass).FullName);
    }

    [Fact]
    public void Rule_fails_on_a_type_calling_IgnoreQueryFilters()
    {
        var act = () => TypeDependencyRules.ShouldCallOnlyFrom(
            typeof(TypeCallingIgnoreQueryFilters).Assembly,
            typeof(EntityFrameworkQueryableExtensions),
            nameof(EntityFrameworkQueryableExtensions.IgnoreQueryFilters),
            typeof(TenantFilterBypass),
            "Cotejo.ArchitectureTests.Fixtures.ForbiddenIgnoreQueryFilters");

        act.Should().Throw<Exception>().Which.Message.Should().Contain(nameof(TypeCallingIgnoreQueryFilters));
    }

    [Fact]
    public void ITenantOwned_lives_in_Domain_Abstractions() =>
        typeof(ITenantOwned).Namespace.Should().Be("Cotejo.Domain.Abstractions");
}
