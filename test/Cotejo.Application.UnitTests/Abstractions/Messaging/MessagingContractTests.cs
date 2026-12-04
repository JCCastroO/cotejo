using System.Reflection;
using Cotejo.Application.Abstractions.Messaging;
using Cotejo.Application.Ledger.IntegrationEvents;
using Cotejo.Domain.Results;

namespace Cotejo.Application.UnitTests.Abstractions.Messaging;

/// <summary>
/// Issue #27: shapes of the messaging contracts in <c>Cotejo.Application.Abstractions.Messaging</c>
/// (ADR-0008 section 1).
/// </summary>
public sealed class MessagingContractTests
{
    private const string MessagingNamespace = "Cotejo.Application.Abstractions.Messaging";

    private static readonly string[] ForbiddenOutboxVerbs =
        ["Send", "Publish", "Flush", "Save", "Commit", "Dispatch"];

    [Theory]
    [InlineData(typeof(IIntegrationEvent))]
    [InlineData(typeof(IIntegrationEventHandler<>))]
    [InlineData(typeof(IOutbox))]
    [InlineData(typeof(IntegrationEventRegistry))]
    public void Messaging_contracts_live_in_the_shared_kernel_messaging_namespace(Type type) =>
        type.Namespace.Should().Be(MessagingNamespace);

    [Fact]
    public void Integration_event_exposes_event_id_occurred_at_and_tenant_id()
    {
        var properties = typeof(IIntegrationEvent).GetProperties()
            .ToDictionary(property => property.Name, property => property.PropertyType);

        properties.Should().BeEquivalentTo(new Dictionary<string, Type>
        {
            ["EventId"] = typeof(Guid),
            ["OccurredAt"] = typeof(DateTimeOffset),
            ["TenantId"] = typeof(Guid),
        });
        typeof(IIntegrationEvent).GetMethods().Where(method => !method.IsSpecialName).Should().BeEmpty();
    }

    [Theory]
    [InlineData(typeof(IIntegrationEvent))]
    [InlineData(typeof(IIntegrationEventHandler<>))]
    [InlineData(typeof(IIntegrationEventHandler<TestChargeRecorded>))]
    public void Integration_event_contracts_implement_no_Mediator_interface(Type type)
    {
        var mediatorAssembly = typeof(Mediator.INotification).Assembly;

        type.GetInterfaces()
            .Should().NotContain(
                implemented => implemented.Assembly == mediatorAssembly
                    || (implemented.Namespace ?? string.Empty).StartsWith("Mediator", StringComparison.Ordinal),
                "ADR-0008 section 2: integration events and their handlers do not use Mediator");
    }

    [Fact]
    public void Handler_is_constrained_to_integration_events()
    {
        var parameter = typeof(IIntegrationEventHandler<>).GetGenericArguments().Single();

        parameter.GetGenericParameterConstraints().Should().Contain(typeof(IIntegrationEvent));
    }

    [Fact]
    public void Handler_declares_an_instance_consumer_name()
    {
        var consumerName = typeof(IIntegrationEventHandler<>).GetProperty("ConsumerName");

        consumerName.Should().NotBeNull();
        consumerName!.PropertyType.Should().Be<string>();
        consumerName.GetMethod!.IsStatic.Should().BeFalse();
        consumerName.SetMethod.Should().BeNull("the consumer name is fixed by the handler, never assigned");
    }

    [Fact]
    public void Handler_consumer_name_is_whatever_the_handler_declares_not_its_CLR_name()
    {
        IIntegrationEventHandler<TestChargeRecorded> handler = new RenamedChargeHandlerV2();

        handler.ConsumerName.Should().Be("reconciliation.import-charge");
    }

    [Fact]
    public void Handler_handles_one_event_and_returns_a_Result()
    {
        var handle = typeof(IIntegrationEventHandler<TestChargeRecorded>).GetMethods()
            .Where(method => !method.IsSpecialName)
            .Should().ContainSingle().Subject;

        handle.Name.Should().Be("HandleAsync");
        handle.ReturnType.Should().Be<ValueTask<Result>>();
        handle.GetParameters().Select(parameter => parameter.ParameterType)
            .Should().Equal(typeof(TestChargeRecorded), typeof(CancellationToken));
    }

    [Fact]
    public void Handler_documentation_says_handlers_must_be_idempotent()
    {
        var source = File.ReadAllText(SourceFile("src", "Cotejo.Application", "Abstractions", "Messaging", "IIntegrationEventHandler.cs"));

        source.Should().MatchRegex(@"///.*\bmust be idempotent\b");
        source.Should().MatchRegex(@"///.*\bConsumerName\b|///.*\bconsumer name\b");
    }

    [Fact]
    public void Outbox_port_exposes_only_enqueue_members()
    {
        var members = typeof(IOutbox).GetMembers(BindingFlags.Public | BindingFlags.Instance | BindingFlags.Static);

        members.Should().NotBeEmpty();
        members.Should().OnlyContain(
            member => member.MemberType == MemberTypes.Method && member.Name == "Enqueue",
            "the outbox port only adds a row to the current unit of work (ADR-0008 section 1)");
        members.Select(member => member.Name).Should().NotContain(
            name => ForbiddenOutboxVerbs.Any(verb => name.Contains(verb, StringComparison.OrdinalIgnoreCase)));
        typeof(IOutbox).GetInterfaces().Should().BeEmpty("an inherited interface could add Send/Publish/Flush members");
    }

    [Fact]
    public void Outbox_enqueue_is_synchronous_and_takes_the_event_and_its_aggregate()
    {
        var enqueue = typeof(IOutbox).GetMethods().Should().ContainSingle().Subject;

        enqueue.ReturnType.Should().Be(typeof(void), "enqueue does not save or commit, so there is nothing to await");
        enqueue.GetParameters().Select(parameter => (parameter.ParameterType, parameter.Name))
            .Should().Equal(
                (typeof(IIntegrationEvent), "evt"),
                (typeof(string), "aggregateType"),
                (typeof(Guid), "aggregateId"));
    }

    private static string SourceFile(params string[] relative)
    {
        var start = Path.GetDirectoryName(typeof(MessagingContractTests).Assembly.Location)!;

        for (var directory = new DirectoryInfo(start); directory is not null; directory = directory.Parent)
        {
            if (File.Exists(Path.Combine(directory.FullName, "Cotejo.slnx")))
            {
                return Path.Combine([directory.FullName, .. relative]);
            }
        }

        throw new InvalidOperationException($"Cotejo.slnx was not found above {start}.");
    }

    /// <summary>A handler whose class name has nothing to do with its consumer name.</summary>
    private sealed class RenamedChargeHandlerV2 : IIntegrationEventHandler<TestChargeRecorded>
    {
        public string ConsumerName => "reconciliation.import-charge";

        public ValueTask<Result> HandleAsync(TestChargeRecorded integrationEvent, CancellationToken cancellationToken) =>
            ValueTask.FromResult(Result.Success());
    }
}
