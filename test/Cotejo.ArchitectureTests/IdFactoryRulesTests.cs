using System.Reflection;
using Cotejo.ArchitectureTests.Rules;
using Cotejo.Domain.Abstractions;

namespace Cotejo.ArchitectureTests;

/// <summary>
/// Issue #24: <see cref="EntityId"/> is the only type in <c>src/</c> that calls
/// <see cref="Guid.CreateVersion7()"/> (any overload), so every entity id is a UUID v7 from one
/// factory.
/// </summary>
public class IdFactoryRulesTests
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
            "a new src/ project must be added to the CreateVersion7 rule (AppHost is not referenced)");

    [Theory]
    [MemberData(nameof(InspectedSourceProjects))]
    public void Only_EntityId_calls_Guid_CreateVersion7(string project) =>
        TypeDependencyRules.ShouldCallOnlyFrom(
            Assembly.Load(new AssemblyName(project)),
            typeof(Guid),
            nameof(Guid.CreateVersion7),
            typeof(EntityId));

    [Fact]
    public void EntityId_does_call_Guid_CreateVersion7()
    {
        // Guards the rule above against silently matching nothing.
        var act = () => TypeDependencyRules.ShouldCallOnlyFrom(
            typeof(EntityId).Assembly,
            typeof(Guid),
            nameof(Guid.CreateVersion7),
            allowedCaller: typeof(AggregateRoot));

        act.Should().Throw<Exception>()
            .Which.Message.Should().Contain(typeof(EntityId).FullName).And.Contain("System.Guid::CreateVersion7");
    }
}
