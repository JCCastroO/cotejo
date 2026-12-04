using Cotejo.Application.Abstractions.Messaging;
using Cotejo.Application.Ledger.IntegrationEvents;
using Cotejo.Application.Reconciliation.IntegrationEvents;
using Cotejo.Application.UnitTests.Abstractions.Messaging.Fixtures;

namespace Cotejo.Application.UnitTests.Abstractions.Messaging;

/// <summary>
/// Issue #27: registration rules of <see cref="IntegrationEventRegistry"/> (ADR-0008 section 8).
/// </summary>
public sealed class IntegrationEventRegistryTests
{
    [Theory]
    [InlineData("ledger.charge-recorded.v1")]
    [InlineData("ledger.charge-recorded.v2")]
    [InlineData("ledger.charge-recorded.v10")]
    [InlineData("ledger.charge-3ds-recorded.v1")]
    [InlineData("ledger.recorded.v1")]
    public void Register_accepts_a_well_formed_name_of_the_owning_module(string name)
    {
        var registry = new IntegrationEventRegistry();

        registry.Register<TestChargeRecorded>(name);

        registry.TryGetType(name, out var type).Should().BeTrue();
        type.Should().Be<TestChargeRecorded>();
        registry.TryGetName(typeof(TestChargeRecorded), out var registeredName).Should().BeTrue();
        registeredName.Should().Be(name);
    }

    [Theory]
    [InlineData("")]
    [InlineData(" ")]
    [InlineData("ledger")]
    [InlineData("ledger.charge-recorded")]
    [InlineData("ledger.charge-recorded.1")]
    [InlineData("ledger.charge-recorded.v")]
    [InlineData("ledger.charge-recorded.v0")]
    [InlineData("ledger.charge-recorded.v01")]
    [InlineData("ledger.charge-recorded.V1")]
    [InlineData("Ledger.charge-recorded.v1")]
    [InlineData("ledger.ChargeRecorded.v1")]
    [InlineData("ledger.charge_recorded.v1")]
    [InlineData("ledger.charge recorded.v1")]
    [InlineData("ledger..v1")]
    [InlineData("ledger.charge-recorded.v1 ")]
    [InlineData(" ledger.charge-recorded.v1")]
    [InlineData("ledger.charge-recorded.v1\n")]
    [InlineData("ledger.charge.recorded.v1")]
    [InlineData("ledger2.charge-recorded.v1")]
    [InlineData("Cotejo.Application.Ledger.IntegrationEvents.TestChargeRecorded")]
    public void Register_rejects_a_malformed_name(string name)
    {
        var registry = new IntegrationEventRegistry();

        var register = () => registry.Register<TestChargeRecorded>(name);

        register.Should().Throw<ArgumentException>().WithMessage("*<module>.<event-kebab>.v<N>*");
        registry.TryGetName(typeof(TestChargeRecorded), out _).Should().BeFalse();
    }

    [Fact]
    public void Register_rejects_a_null_name()
    {
        var registry = new IntegrationEventRegistry();

        var register = () => registry.Register<TestChargeRecorded>(null!);

        register.Should().Throw<ArgumentNullException>();
    }

    [Theory]
    [InlineData("reconciliation.charge-recorded.v1")]
    [InlineData("closing.charge-recorded.v1")]
    [InlineData("ledgers.charge-recorded.v1")]
    public void Register_rejects_a_module_prefix_other_than_the_owning_module(string name)
    {
        var registry = new IntegrationEventRegistry();

        var register = () => registry.Register<TestChargeRecorded>(name);

        register.Should().Throw<ArgumentException>()
            .WithMessage("*'ledger'*Cotejo.Application.Ledger.IntegrationEvents*");
    }

    [Fact]
    public void Register_accepts_the_prefix_of_another_owning_module()
    {
        var registry = new IntegrationEventRegistry();

        registry.Register<TestRunCompleted>("reconciliation.run-completed.v1");

        registry.TryGetType("reconciliation.run-completed.v1", out var type).Should().BeTrue();
        type.Should().Be<TestRunCompleted>();
    }

    [Fact]
    public void Register_rejects_an_event_outside_a_module_IntegrationEvents_namespace()
    {
        var registry = new IntegrationEventRegistry();

        var register = () => registry.Register<TestEventWithoutModule>("ledger.without-module.v1");

        register.Should().Throw<ArgumentException>()
            .WithMessage("*Cotejo.Application.<Module>.IntegrationEvents*");
    }

    [Fact]
    public void Register_rejects_a_duplicate_name()
    {
        var registry = new IntegrationEventRegistry();
        registry.Register<TestChargeRecorded>("ledger.charge-recorded.v1");

        var register = () => registry.Register<TestChargeCancelled>("ledger.charge-recorded.v1");

        register.Should().Throw<InvalidOperationException>()
            .WithMessage("*ledger.charge-recorded.v1*already*TestChargeRecorded*");
        registry.TryGetName(typeof(TestChargeCancelled), out _).Should().BeFalse();
        registry.TryGetType("ledger.charge-recorded.v1", out var type).Should().BeTrue();
        type.Should().Be<TestChargeRecorded>();
    }

    [Fact]
    public void Register_rejects_the_same_name_and_type_registered_twice()
    {
        var registry = new IntegrationEventRegistry();
        registry.Register<TestChargeRecorded>("ledger.charge-recorded.v1");

        var register = () => registry.Register<TestChargeRecorded>("ledger.charge-recorded.v1");

        register.Should().Throw<InvalidOperationException>();
    }

    [Fact]
    public void Register_rejects_one_CLR_type_under_two_names()
    {
        var registry = new IntegrationEventRegistry();
        registry.Register<TestChargeRecorded>("ledger.charge-recorded.v1");

        var register = () => registry.Register<TestChargeRecorded>("ledger.charge-booked.v1");

        register.Should().Throw<InvalidOperationException>()
            .WithMessage("*TestChargeRecorded*already*ledger.charge-recorded.v1*");
        registry.TryGetType("ledger.charge-booked.v1", out _).Should().BeFalse();
    }

    [Theory]
    [InlineData(typeof(IIntegrationEvent))]
    [InlineData(typeof(string))]
    public void Register_by_type_rejects_a_type_that_is_not_a_concrete_integration_event(Type type)
    {
        var registry = new IntegrationEventRegistry();

        var register = () => registry.Register(type, "ledger.charge-recorded.v1");

        register.Should().Throw<ArgumentException>();
    }

    [Fact]
    public void Register_by_type_behaves_like_the_generic_overload()
    {
        var registry = new IntegrationEventRegistry();

        registry.Register(typeof(TestChargeRecorded), "ledger.charge-recorded.v1");

        registry.TryGetName(typeof(TestChargeRecorded), out var name).Should().BeTrue();
        name.Should().Be("ledger.charge-recorded.v1");
    }

    [Fact]
    public void Lookups_of_unregistered_names_and_types_return_false()
    {
        var registry = new IntegrationEventRegistry();

        registry.TryGetType("ledger.charge-recorded.v1", out var type).Should().BeFalse();
        type.Should().BeNull();
        registry.TryGetName(typeof(TestChargeRecorded), out var name).Should().BeFalse();
        name.Should().BeNull();
    }

    [Fact]
    public void Registries_are_independent_so_tests_can_register_test_only_events()
    {
        var first = new IntegrationEventRegistry();
        var second = new IntegrationEventRegistry();

        first.Register<TestChargeRecorded>("ledger.charge-recorded.v1");

        second.TryGetName(typeof(TestChargeRecorded), out _).Should().BeFalse();
    }
}
