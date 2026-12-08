using Cotejo.Application.Abstractions.Messaging;
using Cotejo.Application.Abstractions.MultiTenancy;
using Cotejo.Application.Ledger.IntegrationEvents;
using Cotejo.Application.Reconciliation.IntegrationEvents;
using Cotejo.Application.UnitTests.Abstractions.Messaging.Fixtures;
using Microsoft.Extensions.DependencyInjection;

namespace Cotejo.Application.UnitTests.Abstractions.Messaging;

/// <summary>
/// Issue #30: the dispatcher runs every <see cref="IIntegrationEventHandler{TEvent}"/> registered for an
/// event's runtime type, each in its own DI scope, and reports one result per handler (ADR-0008
/// section 2). No database: handlers are test doubles recording what they saw.
/// </summary>
public sealed class IntegrationEventDispatcherTests
{
    private static readonly TestChargeRecorded Charge = new(
        Guid.CreateVersion7(),
        new DateTimeOffset(2026, 12, 5, 10, 0, 0, TimeSpan.Zero),
        Guid.NewGuid(),
        "charge-1",
        100.50m);

    private static ServiceProvider Build(Action<IServiceCollection> registerHandlers, bool addConsumerExecution = true)
    {
        var services = new ServiceCollection();
        services.AddSingleton<DispatchJournal>();
        services.AddSingleton<ConsumerExecutionJournal>();
        services.AddSingleton<CancelSwitch>();
        services.AddScoped<ScopeProbe>();
        if (addConsumerExecution)
        {
            services.AddScoped<IConsumerExecution, PassThroughConsumerExecution>();
        }

        services.AddIntegrationEventDispatcher();
        registerHandlers(services);

        return services.BuildServiceProvider(new ServiceProviderOptions
        {
            ValidateOnBuild = false, // UnresolvableChargeHandler is meant to fail only when resolved.
            ValidateScopes = true,
        });
    }

    private static IIntegrationEventDispatcher Dispatcher(IServiceProvider provider) =>
        provider.GetRequiredService<IIntegrationEventDispatcher>();

    private static IReadOnlyList<HandlerRun> Runs(IServiceProvider provider) =>
        provider.GetRequiredService<DispatchJournal>().Runs;

    [Fact]
    public async Task Runs_every_handler_registered_for_the_event_runtime_type_and_no_other()
    {
        using var provider = Build(services => services
            .AddIntegrationEventHandler<TestChargeRecorded, FirstChargeHandler>()
            .AddIntegrationEventHandler<TestChargeCancelled, ChargeCancelledHandler>()
            .AddIntegrationEventHandler<TestChargeRecorded, SecondChargeHandler>());
        IIntegrationEvent asMarker = Charge;

        await Dispatcher(provider).DispatchAsync(asMarker, CancellationToken.None);

        Runs(provider).Select(run => run.ConsumerName)
            .Should().Equal(FirstChargeHandler.Name, SecondChargeHandler.Name);
        Runs(provider).Should().OnlyContain(run => ReferenceEquals(run.Event, Charge));
    }

    [Fact]
    public async Task Runs_each_handler_in_its_own_new_scope_and_disposes_it()
    {
        using var provider = Build(services => services
            .AddIntegrationEventHandler<TestChargeRecorded, FirstChargeHandler>()
            .AddIntegrationEventHandler<TestChargeRecorded, SecondChargeHandler>());
        using var callerScope = provider.CreateScope();
        var callerProbe = callerScope.ServiceProvider.GetRequiredService<ScopeProbe>();

        await Dispatcher(callerScope.ServiceProvider).DispatchAsync(Charge, CancellationToken.None);

        var scopes = Runs(provider).Select(run => run.Scope).ToList();
        scopes.Should().HaveCount(2);
        scopes.Select(scope => scope.Id).Should().OnlyHaveUniqueItems("handlers never share a scope");
        scopes.Should().NotContain(callerProbe, "each handler gets a new scope, not the caller's");
        scopes.Should().OnlyContain(scope => scope.IsDisposed, "the handler scope is disposed after the handler runs");
        callerProbe.IsDisposed.Should().BeFalse();
    }

    [Fact]
    public async Task Returns_a_success_per_handler_with_its_consumer_name_and_type_in_registration_order()
    {
        using var provider = Build(services => services
            .AddIntegrationEventHandler<TestChargeRecorded, FirstChargeHandler>()
            .AddIntegrationEventHandler<TestChargeRecorded, SecondChargeHandler>());

        var results = await Dispatcher(provider).DispatchAsync(Charge, CancellationToken.None);

        results.Select(result => (result.ConsumerName, result.HandlerType, result.IsSuccess, result.ErrorMessage))
            .Should().Equal(
                (FirstChargeHandler.Name, typeof(FirstChargeHandler), true, (string?)null),
                (SecondChargeHandler.Name, typeof(SecondChargeHandler), true, (string?)null));
        results.Should().OnlyContain(result => result.Exception == null);
    }

    [Fact]
    public async Task A_throwing_handler_is_reported_as_a_failure_with_the_exception_message_and_does_not_throw()
    {
        using var provider = Build(services => services
            .AddIntegrationEventHandler<TestChargeRecorded, ThrowingChargeHandler>());

        var dispatch = () => Dispatcher(provider).DispatchAsync(Charge, CancellationToken.None);

        var results = (await dispatch.Should().NotThrowAsync()).Subject;
        var result = results.Should().ContainSingle().Subject;
        result.IsSuccess.Should().BeFalse();
        result.ConsumerName.Should().Be(ThrowingChargeHandler.Name);
        result.HandlerType.Should().Be<ThrowingChargeHandler>();
        result.ErrorMessage.Should().Be(ThrowingChargeHandler.Message);
        result.Exception.Should().BeOfType<InvalidOperationException>();
    }

    [Fact]
    public async Task A_handler_returning_a_failed_result_is_reported_as_a_failure_with_the_error()
    {
        using var provider = Build(services => services
            .AddIntegrationEventHandler<TestChargeRecorded, FailedResultChargeHandler>());

        var results = await Dispatcher(provider).DispatchAsync(Charge, CancellationToken.None);

        var result = results.Should().ContainSingle().Subject;
        result.IsSuccess.Should().BeFalse();
        result.ConsumerName.Should().Be(FailedResultChargeHandler.Name);
        result.ErrorMessage.Should().Contain(FailedResultChargeHandler.Error.Code)
            .And.Contain(FailedResultChargeHandler.Error.Message);
        result.Exception.Should().BeNull();
    }

    [Fact]
    public async Task One_handler_failing_does_not_stop_the_others()
    {
        using var provider = Build(services => services
            .AddIntegrationEventHandler<TestChargeRecorded, FirstChargeHandler>()
            .AddIntegrationEventHandler<TestChargeRecorded, ThrowingChargeHandler>()
            .AddIntegrationEventHandler<TestChargeRecorded, FailedResultChargeHandler>()
            .AddIntegrationEventHandler<TestChargeRecorded, SecondChargeHandler>());

        var results = await Dispatcher(provider).DispatchAsync(Charge, CancellationToken.None);

        Runs(provider).Select(run => run.ConsumerName).Should().Equal(
            FirstChargeHandler.Name, ThrowingChargeHandler.Name, FailedResultChargeHandler.Name, SecondChargeHandler.Name);
        results.Select(result => (result.ConsumerName, result.IsSuccess)).Should().Equal(
            (FirstChargeHandler.Name, true),
            (ThrowingChargeHandler.Name, false),
            (FailedResultChargeHandler.Name, false),
            (SecondChargeHandler.Name, true));
    }

    [Fact]
    public async Task A_handler_that_cannot_be_resolved_is_reported_as_a_failure_and_does_not_throw()
    {
        using var provider = Build(services => services
            .AddIntegrationEventHandler<TestChargeRecorded, UnresolvableChargeHandler>());

        var results = await Dispatcher(provider).DispatchAsync(Charge, CancellationToken.None);

        var result = results.Should().ContainSingle().Subject;
        result.IsSuccess.Should().BeFalse();
        result.ConsumerName.Should().BeNull("the handler never existed, so its consumer name is unknown");
        result.HandlerType.Should().Be<UnresolvableChargeHandler>();
        result.ErrorMessage.Should().Contain(UnresolvableChargeHandler.Message);
    }

    [Fact]
    public async Task A_handler_that_cannot_be_resolved_does_not_stop_the_others()
    {
        using var provider = Build(services => services
            .AddIntegrationEventHandler<TestChargeRecorded, FirstChargeHandler>()
            .AddIntegrationEventHandler<TestChargeRecorded, UnresolvableChargeHandler>()
            .AddIntegrationEventHandler<TestChargeRecorded, SecondChargeHandler>());

        var results = await Dispatcher(provider).DispatchAsync(Charge, CancellationToken.None);

        results.Select(result => (result.HandlerType, result.IsSuccess)).Should().Equal(
            (typeof(FirstChargeHandler), true),
            (typeof(UnresolvableChargeHandler), false),
            (typeof(SecondChargeHandler), true));
        Runs(provider).Select(run => run.ConsumerName).Should().Equal(FirstChargeHandler.Name, SecondChargeHandler.Name);
    }

    [Fact]
    public async Task Each_scope_constructs_only_the_handler_it_runs()
    {
        using var provider = Build(services => services
            .AddIntegrationEventHandler<TestChargeRecorded, FirstChargeHandler>()
            .AddIntegrationEventHandler<TestChargeRecorded, SecondChargeHandler>()
            .AddIntegrationEventHandler<TestChargeRecorded, CountingChargeHandler>());
        CountingChargeHandler.ResetConstructions();

        await Dispatcher(provider).DispatchAsync(Charge, CancellationToken.None);

        CountingChargeHandler.Constructions.Should().Be(1, "the other handlers' scopes never construct it");
    }

    [Fact]
    public async Task A_scope_whose_disposal_throws_fails_its_handler_and_the_next_handler_still_runs()
    {
        using var provider = Build(services => services
            .AddScoped<DisposeFailingDependency>()
            .AddIntegrationEventHandler<TestChargeRecorded, DisposeFailingChargeHandler>()
            .AddIntegrationEventHandler<TestChargeRecorded, SecondChargeHandler>());

        var dispatch = () => Dispatcher(provider).DispatchAsync(Charge, CancellationToken.None);

        var results = (await dispatch.Should().NotThrowAsync()).Subject;
        results.Select(result => (result.ConsumerName, result.IsSuccess)).Should().Equal(
            (DisposeFailingChargeHandler.Name, false),
            (SecondChargeHandler.Name, true));
        results[0].ErrorMessage.Should().Be(DisposeFailingDependency.Message);
        results[0].Exception.Should().BeOfType<InvalidOperationException>();
    }

    [Fact]
    public async Task A_failed_handler_keeps_its_own_failure_when_its_scope_disposal_also_throws()
    {
        using var provider = Build(services => services
            .AddScoped<DisposeFailingDependency>()
            .AddIntegrationEventHandler<TestChargeRecorded, ThrowingDisposeFailingChargeHandler>());

        var results = await Dispatcher(provider).DispatchAsync(Charge, CancellationToken.None);

        results.Should().ContainSingle().Which.ErrorMessage.Should().Be(ThrowingDisposeFailingChargeHandler.Message,
            "the handler's own failure is the first cause");
    }

    [Fact]
    public async Task A_handler_registered_only_through_plain_DI_is_not_dispatched()
    {
        // Documented choice: the handler registry filled by AddIntegrationEventHandler is the only
        // source of handlers, so each scope can construct exactly one handler.
        using var provider = Build(services => services
            .AddScoped<IIntegrationEventHandler<TestChargeRecorded>, FirstChargeHandler>()
            .AddIntegrationEventHandler<TestChargeRecorded, SecondChargeHandler>());

        var results = await Dispatcher(provider).DispatchAsync(Charge, CancellationToken.None);

        results.Select(result => result.ConsumerName).Should().Equal(SecondChargeHandler.Name);
    }

    [Fact]
    public void AddIntegrationEventHandler_registers_the_handler_scoped_under_its_concrete_type_and_in_the_registry()
    {
        var services = new ServiceCollection();

        var returned = services.AddIntegrationEventHandler<TestChargeRecorded, FirstChargeHandler>();

        returned.Should().BeSameAs(services);
        services.Should().ContainSingle(descriptor => descriptor.ServiceType == typeof(FirstChargeHandler))
            .Which.Lifetime.Should().Be(ServiceLifetime.Scoped);
        services.Should().ContainSingle(descriptor => descriptor.ServiceType == typeof(IntegrationEventHandlerRegistry))
            .Which.ImplementationInstance.Should().BeOfType<IntegrationEventHandlerRegistry>()
            .Which.GetHandlerTypes(typeof(TestChargeRecorded)).Should().Equal(typeof(FirstChargeHandler));
    }

    [Fact]
    public void A_handler_registered_twice_for_the_same_event_fails_at_registration()
    {
        var services = new ServiceCollection().AddIntegrationEventHandler<TestChargeRecorded, FirstChargeHandler>();

        var duplicate = () => services.AddIntegrationEventHandler<TestChargeRecorded, FirstChargeHandler>();

        duplicate.Should().Throw<InvalidOperationException>();
    }

    [Fact]
    public async Task One_handler_class_can_handle_two_event_types()
    {
        using var provider = Build(services => services
            .AddIntegrationEventHandler<TestChargeRecorded, TwoEventsHandler>()
            .AddIntegrationEventHandler<TestChargeCancelled, TwoEventsHandler>());
        var cancelled = new TestChargeCancelled(Guid.CreateVersion7(), Charge.OccurredAt, Charge.TenantId, "charge-1");

        var chargeResults = await Dispatcher(provider).DispatchAsync(Charge, CancellationToken.None);
        var cancelledResults = await Dispatcher(provider).DispatchAsync(cancelled, CancellationToken.None);

        chargeResults.Should().ContainSingle().Which.IsSuccess.Should().BeTrue();
        cancelledResults.Should().ContainSingle().Which.IsSuccess.Should().BeTrue();
        provider.GetRequiredService<IntegrationEventHandlerRegistry>().GetHandlerTypes(typeof(TestRunCompleted))
            .Should().BeEmpty();
    }

    [Fact]
    public async Task An_event_without_handlers_returns_no_results()
    {
        using var provider = Build(services => services
            .AddIntegrationEventHandler<TestChargeCancelled, ChargeCancelledHandler>());

        var results = await Dispatcher(provider).DispatchAsync(Charge, CancellationToken.None);

        results.Should().BeEmpty();
        Runs(provider).Should().BeEmpty();
    }

    [Fact]
    public async Task Passes_the_dispatch_cancellation_token_to_each_handler()
    {
        using var provider = Build(services => services
            .AddIntegrationEventHandler<TestChargeRecorded, FirstChargeHandler>());
        using var source = new CancellationTokenSource();

        await Dispatcher(provider).DispatchAsync(Charge, source.Token);

        Runs(provider).Should().ContainSingle().Which.CancellationToken.Should().Be(source.Token);
    }

    [Fact]
    public async Task An_already_cancelled_dispatch_throws_and_runs_no_handler()
    {
        using var provider = Build(services => services
            .AddIntegrationEventHandler<TestChargeRecorded, FirstChargeHandler>());
        using var source = new CancellationTokenSource();
        await source.CancelAsync();

        var dispatch = () => Dispatcher(provider).DispatchAsync(Charge, source.Token);

        await dispatch.Should().ThrowAsync<OperationCanceledException>();
        Runs(provider).Should().BeEmpty();
    }

    [Fact]
    public async Task Cancelling_the_dispatch_while_a_handler_runs_propagates_and_stops_the_remaining_handlers()
    {
        using var provider = Build(services => services
            .AddIntegrationEventHandler<TestChargeRecorded, FirstChargeHandler>()
            .AddIntegrationEventHandler<TestChargeRecorded, CancellingChargeHandler>()
            .AddIntegrationEventHandler<TestChargeRecorded, SecondChargeHandler>());
        var token = provider.GetRequiredService<CancelSwitch>().Source.Token;

        var dispatch = () => Dispatcher(provider).DispatchAsync(Charge, token);

        // Cancellation is the caller's decision (e.g. host shutdown), not a handler failure: it
        // propagates so the relay rolls back its claim and the event is delivered again later.
        await dispatch.Should().ThrowAsync<OperationCanceledException>();
        Runs(provider).Select(run => run.ConsumerName)
            .Should().Equal(FirstChargeHandler.Name, CancellingChargeHandler.Name);
    }

    [Fact]
    public async Task A_cancellation_not_requested_by_the_dispatch_token_is_a_handler_failure()
    {
        using var provider = Build(services => services
            .AddIntegrationEventHandler<TestChargeRecorded, OwnTimeoutChargeHandler>()
            .AddIntegrationEventHandler<TestChargeRecorded, SecondChargeHandler>());

        var results = await Dispatcher(provider).DispatchAsync(Charge, CancellationToken.None);

        results.Select(result => (result.ConsumerName, result.IsSuccess)).Should().Equal(
            (OwnTimeoutChargeHandler.Name, false),
            (SecondChargeHandler.Name, true));
        results[0].Exception.Should().BeAssignableTo<OperationCanceledException>();
    }

    [Fact]
    public async Task Runs_every_handler_through_the_consumer_guard_with_its_consumer_name_and_the_event_id_in_its_own_scope()
    {
        using var provider = Build(services => services
            .AddIntegrationEventHandler<TestChargeRecorded, FirstChargeHandler>()
            .AddIntegrationEventHandler<TestChargeRecorded, SecondChargeHandler>());

        await Dispatcher(provider).DispatchAsync(Charge, CancellationToken.None);

        var calls = provider.GetRequiredService<ConsumerExecutionJournal>().Calls;
        calls.Select(call => (call.ConsumerName, call.EventId)).Should().Equal(
            (FirstChargeHandler.Name, Charge.EventId),
            (SecondChargeHandler.Name, Charge.EventId));
        calls.Select(call => call.Scope).Should().Equal(
            Runs(provider).Select(run => run.Scope),
            "the guard is resolved in the same scope as the handler it wraps");
    }

    [Fact]
    public async Task A_handler_skipped_by_the_consumer_guard_does_not_run_and_is_a_success()
    {
        using var provider = Build(
            services => services
                .AddScoped<IConsumerExecution, SkippingConsumerExecution>()
                .AddIntegrationEventHandler<TestChargeRecorded, FirstChargeHandler>(),
            addConsumerExecution: false);

        var results = await Dispatcher(provider).DispatchAsync(Charge, CancellationToken.None);

        Runs(provider).Should().BeEmpty("the guard decides whether the handler body runs");
        provider.GetRequiredService<ConsumerExecutionJournal>().Calls.Should().ContainSingle()
            .Which.ConsumerName.Should().Be(FirstChargeHandler.Name);
        var result = results.Should().ContainSingle().Subject;
        result.IsSuccess.Should().BeTrue();
        result.ConsumerName.Should().Be(FirstChargeHandler.Name);
    }

    [Fact]
    public async Task Without_a_consumer_guard_registered_every_handler_fails_and_none_runs_unguarded()
    {
        using var provider = Build(
            services => services
                .AddIntegrationEventHandler<TestChargeRecorded, FirstChargeHandler>()
                .AddIntegrationEventHandler<TestChargeRecorded, SecondChargeHandler>(),
            addConsumerExecution: false);

        var results = await Dispatcher(provider).DispatchAsync(Charge, CancellationToken.None);

        Runs(provider).Should().BeEmpty("a handler never runs without the idempotency guard");
        results.Select(result => (result.ConsumerName, result.IsSuccess)).Should().Equal(
            (FirstChargeHandler.Name, false),
            (SecondChargeHandler.Name, false));
        results.Should().OnlyContain(result => result.ErrorMessage!.Contains(nameof(IConsumerExecution), StringComparison.Ordinal));
    }

    [Fact]
    public async Task Sets_the_tenant_of_the_event_in_each_handler_scope_before_the_handler_is_resolved()
    {
        using var provider = Build(services =>
        {
            services.AddSingleton<TenantJournal>();
            services.AddIntegrationEventHandler<TestChargeRecorded, TenantProbeChargeHandler>();
            services.AddIntegrationEventHandler<TestChargeRecorded, FirstChargeHandler>();
        });

        var results = await Dispatcher(provider).DispatchAsync(Charge, CancellationToken.None);

        results.Should().OnlyContain(result => result.IsSuccess);
        provider.GetRequiredService<TenantJournal>().Tenants.Should().Equal(Charge.TenantId);
    }

    [Fact]
    public async Task Does_not_set_the_tenant_of_the_caller_scope()
    {
        using var provider = Build(services => services
            .AddIntegrationEventHandler<TestChargeRecorded, FirstChargeHandler>());
        using var callerScope = provider.CreateScope();

        await Dispatcher(callerScope.ServiceProvider).DispatchAsync(Charge, CancellationToken.None);

        callerScope.ServiceProvider.GetRequiredService<ITenantContext>().TryGetTenantId(out _).Should().BeFalse();
    }

    [Fact]
    public async Task An_event_with_an_empty_tenant_fails_the_handler_without_running_it()
    {
        using var provider = Build(services => services
            .AddIntegrationEventHandler<TestChargeRecorded, FirstChargeHandler>());
        var noTenant = Charge with { TenantId = Guid.Empty };

        var results = await Dispatcher(provider).DispatchAsync(noTenant, CancellationToken.None);

        results.Should().ContainSingle().Which.IsSuccess.Should().BeFalse();
        Runs(provider).Should().BeEmpty();
    }

    [Fact]
    public async Task A_null_event_is_rejected()
    {
        using var provider = Build(_ => { });

        var dispatch = () => Dispatcher(provider).DispatchAsync(null!, CancellationToken.None);

        await dispatch.Should().ThrowAsync<ArgumentNullException>();
    }

    [Fact]
    public void Dispatcher_types_live_in_the_shared_kernel_messaging_namespace()
    {
        typeof(IIntegrationEventDispatcher).Namespace.Should().Be("Cotejo.Application.Abstractions.Messaging");
        typeof(IntegrationEventDispatcher).Namespace.Should().Be("Cotejo.Application.Abstractions.Messaging");
        typeof(IntegrationEventHandlerResult).Namespace.Should().Be("Cotejo.Application.Abstractions.Messaging");
    }

    [Fact]
    public void AddApplication_registers_the_dispatcher_as_a_singleton()
    {
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddTestMetrics();

        services.AddApplication();
        services.AddTestInfrastructurePorts();

        services.Should().ContainSingle(descriptor => descriptor.ServiceType == typeof(IIntegrationEventDispatcher))
            .Which.Lifetime.Should().Be(ServiceLifetime.Singleton);
        using var provider = services.BuildServiceProvider(new ServiceProviderOptions
        {
            ValidateOnBuild = true,
            ValidateScopes = true,
        });
        provider.GetRequiredService<IIntegrationEventDispatcher>().Should().BeOfType<IntegrationEventDispatcher>();
    }
}
