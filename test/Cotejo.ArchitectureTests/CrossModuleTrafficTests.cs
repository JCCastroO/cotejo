using System.Reflection;
using Cotejo.ArchitectureTests.Rules;

namespace Cotejo.ArchitectureTests;

/// <summary>
/// Issue #35: modules talk only through integration events (spec 0001, ADR-0006 section 5,
/// ADR-0008). No Mediator request or handler crosses a module, integration events are sealed
/// contract records, and integration-event handlers live in the consumer module along matrix edges.
/// </summary>
/// <remarks>
/// The modules have no requests, integration events or handlers yet, so today these rules pass on
/// an empty set. That each rule reports a violation is proven by <see cref="ViolationProofTests"/>.
/// </remarks>
public class CrossModuleTrafficTests
{
    /// <summary>The module layers that can see Mediator types (Domain has no packages).</summary>
    public static TheoryData<string> MediatorLayers => new([LayerGraph.Application, LayerGraph.Data]);

    /// <summary>Every src assembly that can see <c>IIntegrationEvent</c> (all reference Application).</summary>
    public static TheoryData<string> MessagingAssemblies =>
        new([LayerGraph.Application, LayerGraph.Data, LayerGraph.Cache, LayerGraph.Transport, LayerGraph.Identity, LayerGraph.Api]);

    [Theory]
    [MemberData(nameof(MediatorLayers))]
    public void No_module_references_a_Mediator_request_or_handler_of_another_module(string layer) =>
        MediatorTrafficRules.ShouldNotReferenceOtherModulesMediatorTypes(
            Load(layer),
            [Load(LayerGraph.Application)],
            ModuleGraph.Boundaries);

    [Theory]
    [MemberData(nameof(MessagingAssemblies))]
    public void Integration_events_are_sealed_records_of_contract_members_in_their_module_IntegrationEvents(string project) =>
        IntegrationEventContractRules.ShouldBeSealedContractRecords(Load(project), ModuleGraph.Boundaries);

    [Theory]
    [MemberData(nameof(MessagingAssemblies))]
    public void Integration_event_handlers_live_in_the_consumer_module_and_follow_the_matrix(string project) =>
        IntegrationEventHandlerRules.ShouldHandleOnlyMatrixEventsFromConsumerModule(Load(project), ModuleGraph.Boundaries);

    private static Assembly Load(string project) => Assembly.Load(new AssemblyName(project));
}
