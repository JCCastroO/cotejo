using Cotejo.Application.Abstractions.Messaging;
using Cotejo.Application.Ledger.IntegrationEvents;
using Cotejo.Application.Reconciliation.IntegrationEvents;
using Microsoft.Extensions.DependencyInjection;

namespace Cotejo.Application.UnitTests.Abstractions.Messaging;

/// <summary>
/// Issue #27: modules declare their integration events from their registration method
/// (ADR-0006), and the registry built from those calls is what <c>AddApplication()</c> exposes.
/// </summary>
public sealed class IntegrationEventRegistrationTests
{
    private static ServiceProvider Build(IServiceCollection services) =>
        services.BuildServiceProvider(new ServiceProviderOptions
        {
            ValidateOnBuild = true,
            ValidateScopes = true,
        });

    [Fact]
    public void AddApplication_registers_one_singleton_registry()
    {
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddTestMetrics();

        services.AddApplication();
        services.AddTestInfrastructurePorts();

        var registration = services.Should()
            .ContainSingle(descriptor => descriptor.ServiceType == typeof(IntegrationEventRegistry)).Subject;
        registration.Lifetime.Should().Be(ServiceLifetime.Singleton);
        using var provider = Build(services);
        provider.GetRequiredService<IntegrationEventRegistry>()
            .Should().BeSameAs(provider.GetRequiredService<IntegrationEventRegistry>());
    }

    [Fact]
    public void An_event_registered_from_a_module_registration_method_is_in_the_resolved_registry()
    {
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddTestMetrics();
        services.AddApplication();
        services.AddTestInfrastructurePorts();

        services.AddTestLedgerModule().AddTestReconciliationModule();

        using var provider = Build(services);
        var registry = provider.GetRequiredService<IntegrationEventRegistry>();
        registry.TryGetType("ledger.charge-recorded.v1", out var charge).Should().BeTrue();
        charge.Should().Be<TestChargeRecorded>();
        registry.TryGetType("reconciliation.run-completed.v1", out var run).Should().BeTrue();
        run.Should().Be<TestRunCompleted>();
    }

    [Fact]
    public void A_module_registration_works_before_AddApplication_and_shares_the_same_registry()
    {
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddTestMetrics();

        services.AddTestLedgerModule();
        services.AddApplication();
        services.AddTestInfrastructurePorts();

        services.Count(descriptor => descriptor.ServiceType == typeof(IntegrationEventRegistry)).Should().Be(1);
        using var provider = Build(services);
        provider.GetRequiredService<IntegrationEventRegistry>()
            .TryGetName(typeof(TestChargeRecorded), out _).Should().BeTrue();
    }

    [Fact]
    public void AddIntegrationEvent_returns_the_same_collection_for_chaining()
    {
        var services = new ServiceCollection();

        var returned = services.AddIntegrationEvent<TestChargeRecorded>("ledger.charge-recorded.v1");

        returned.Should().BeSameAs(services);
    }

    [Fact]
    public void An_invalid_registration_fails_at_registration_time_so_startup_fails()
    {
        var services = new ServiceCollection();
        services.AddIntegrationEvent<TestChargeRecorded>("ledger.charge-recorded.v1");

        var duplicate = () => services.AddIntegrationEvent<TestChargeCancelled>("ledger.charge-recorded.v1");
        var malformed = () => services.AddIntegrationEvent<TestChargeCancelled>("Ledger.ChargeCancelled");

        duplicate.Should().Throw<InvalidOperationException>();
        malformed.Should().Throw<ArgumentException>();
    }

    [Fact]
    public void Separate_service_collections_have_separate_registries()
    {
        var first = new ServiceCollection().AddIntegrationEvent<TestChargeRecorded>("ledger.charge-recorded.v1");
        var second = new ServiceCollection().AddIntegrationEvent<TestChargeRecorded>("ledger.charge-recorded.v1");

        using var firstProvider = Build(first);
        using var secondProvider = Build(second);

        firstProvider.GetRequiredService<IntegrationEventRegistry>()
            .Should().NotBeSameAs(secondProvider.GetRequiredService<IntegrationEventRegistry>());
    }
}

/// <summary>
/// Test-only module registrations, shaped like <c>LedgerModule.AddLedger()</c>: a module declares
/// its integration events from its own registration method.
/// </summary>
internal static class TestModuleRegistrations
{
    public static IServiceCollection AddTestLedgerModule(this IServiceCollection services) =>
        services.AddIntegrationEvent<TestChargeRecorded>("ledger.charge-recorded.v1");

    public static IServiceCollection AddTestReconciliationModule(this IServiceCollection services) =>
        services.AddIntegrationEvent<TestRunCompleted>("reconciliation.run-completed.v1");
}
