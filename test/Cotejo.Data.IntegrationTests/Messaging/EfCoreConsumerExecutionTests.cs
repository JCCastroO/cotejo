using Cotejo.Application.Abstractions.Messaging;
using Cotejo.Application.Ledger.IntegrationEvents;
using Cotejo.Data.IntegrationTests.Infrastructure;
using Cotejo.Data.IntegrationTests.Messaging.Fixtures;
using Cotejo.Data.Messaging;
using Cotejo.Domain.Results;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;

namespace Cotejo.Data.IntegrationTests.Messaging;

/// <summary>
/// Task #32: the consumer idempotency guard (<see cref="EfCoreConsumerExecution"/>, the
/// <see cref="IConsumerExecution"/> registered by <c>AddData()</c>) runs each delivery of an event to a
/// consumer at most once, keyed by <c>(consumer name, event id)</c>, in a transaction on the handler's
/// scoped <see cref="CotejoDbContext"/>. Most tests go through the real dispatcher and relay composed
/// like the Api (<see cref="RelayTestHost"/>).
/// </summary>
[Collection(PostgreSqlCollection.Name)]
public sealed class EfCoreConsumerExecutionTests(PostgreSqlFixture postgres) : IAsyncLifetime
{
    private MigratedDatabase _database = null!;

    public async Task InitializeAsync()
    {
        _database = await MigratedDatabase.CreateAsync(postgres.ConnectionString, "consumer_guard");
        await _database.ExecuteAsync(GuardSideEffects.CreateTableSql);
    }

    public async Task DisposeAsync() => await _database.DisposeAsync();

    [Fact]
    public void AddData_registers_the_guard_scoped()
    {
        using var host = RelayTestHost.Create(_database.ConnectionString);
        using var first = host.Services.CreateScope();
        using var second = host.Services.CreateScope();

        var guard = first.ServiceProvider.GetRequiredService<IConsumerExecution>();

        guard.Should().BeOfType<EfCoreConsumerExecution>();
        first.ServiceProvider.GetRequiredService<IConsumerExecution>().Should().BeSameAs(guard);
        second.ServiceProvider.GetRequiredService<IConsumerExecution>().Should().NotBeSameAs(guard);
    }

    [Fact]
    public async Task A_duplicate_delivery_runs_the_side_effect_once()
    {
        var journal = new DeliveryJournal();
        using var host = CreateHost(services => services
            .AddSingleton(journal)
            .AddSingleton(new GuardOutcomeSwitch())
            .AddIntegrationEventHandler<RelayTestChargeRecorded, SideEffectChargeHandler>());
        var evt = RelayTestEvents.NewChargeRecorded();
        var dispatcher = host.Services.GetRequiredService<IIntegrationEventDispatcher>();

        var first = await dispatcher.DispatchAsync(evt, CancellationToken.None);
        var duplicate = await dispatcher.DispatchAsync(evt, CancellationToken.None);

        first.Should().ContainSingle().Which.IsSuccess.Should().BeTrue();
        duplicate.Should().ContainSingle().Which.IsSuccess.Should().BeTrue("an already processed delivery is skipped, not failed");
        journal.EventsOf(SideEffectChargeHandler.Name).Should().ContainSingle("the handler body runs once");
        (await GuardSideEffects.ReadAsync(_database)).Should().Equal((evt.EventId, SideEffectChargeHandler.Name));
        (await GuardSideEffects.ReadKeysAsync(_database)).Should().Equal(
            [(SideEffectChargeHandler.Name, evt.EventId)],
            "the key is the handler's stable consumer name, not its CLR type name");
    }

    [Fact]
    public async Task A_message_redelivered_by_the_relay_runs_the_side_effect_once()
    {
        var journal = new DeliveryJournal();
        using var host = CreateHost(services => services
            .AddSingleton(journal)
            .AddSingleton(new GuardOutcomeSwitch())
            .AddIntegrationEventHandler<RelayTestChargeRecorded, SideEffectChargeHandler>());
        var evt = RelayTestEvents.NewChargeRecorded();
        await host.EnqueueAsync([evt]);
        (await host.Relay.ProcessBatchAsync(CancellationToken.None)).Should().Be(1);

        // As after a relay crash between the handler's commit and the claim's commit.
        await _database.ExecuteAsync("UPDATE messaging.outbox_messages SET processed_at = NULL WHERE id = $1", evt.EventId);
        (await host.Relay.ProcessBatchAsync(CancellationToken.None)).Should().Be(1, "the message is delivered again");

        journal.EventsOf(SideEffectChargeHandler.Name).Should().ContainSingle();
        (await GuardSideEffects.ReadAsync(_database)).Should().ContainSingle();
        (await _database.ReadOutboxStatesAsync()).Should().ContainSingle().Which.ProcessedAt.Should().NotBeNull(
            "a skipped delivery is a success, so the message is marked processed");
    }

    [Theory]
    [InlineData(GuardOutcome.FailResult)]
    [InlineData(GuardOutcome.Throw)]
    public async Task A_failing_handler_records_no_key_and_its_side_effect_is_rolled_back(GuardOutcome failure)
    {
        var journal = new DeliveryJournal();
        var outcome = new GuardOutcomeSwitch { Outcome = failure };
        using var host = CreateHost(services => services
            .AddSingleton(journal)
            .AddSingleton(outcome)
            .AddIntegrationEventHandler<RelayTestChargeRecorded, SideEffectChargeHandler>());
        var evt = RelayTestEvents.NewChargeRecorded();
        var dispatcher = host.Services.GetRequiredService<IIntegrationEventDispatcher>();

        var failed = await dispatcher.DispatchAsync(evt, CancellationToken.None);

        var result = failed.Should().ContainSingle().Subject;
        result.IsSuccess.Should().BeFalse();
        result.ErrorMessage.Should().Contain(failure == GuardOutcome.Throw ? GuardOutcomeSwitch.ExceptionMessage : GuardOutcomeSwitch.ErrorCode);
        journal.EventsOf(SideEffectChargeHandler.Name).Should().ContainSingle("the handler ran and wrote its side effect");
        (await GuardSideEffects.ReadAsync(_database)).Should().BeEmpty("the side effect is rolled back with the transaction");
        (await GuardSideEffects.ReadKeysAsync(_database)).Should().BeEmpty("a failed delivery is not marked processed");

        outcome.Outcome = GuardOutcome.Succeed;
        var retried = await dispatcher.DispatchAsync(evt, CancellationToken.None);

        retried.Should().ContainSingle().Which.IsSuccess.Should().BeTrue();
        journal.EventsOf(SideEffectChargeHandler.Name).Should().HaveCount(2, "the redelivery runs the handler again");
        (await GuardSideEffects.ReadAsync(_database)).Should().Equal((evt.EventId, SideEffectChargeHandler.Name));
        (await GuardSideEffects.ReadKeysAsync(_database)).Should().Equal((SideEffectChargeHandler.Name, evt.EventId));
    }

    [Fact]
    public async Task Two_concurrent_deliveries_of_the_same_event_to_the_same_consumer_run_once()
    {
        var gate = new GuardGate();
        using var host = CreateHost(services => services
            .AddSingleton(gate)
            .AddIntegrationEventHandler<RelayTestChargeRecorded, GatedSideEffectChargeHandler>());
        var evt = RelayTestEvents.NewChargeRecorded();
        var dispatcher = host.Services.GetRequiredService<IIntegrationEventDispatcher>();

        var first = Task.Run(() => dispatcher.DispatchAsync(evt, CancellationToken.None));
        await gate.FirstEntered.WaitAsync(GuardGate.Timeout);
        var second = Task.Run(() => dispatcher.DispatchAsync(evt, CancellationToken.None));
        var secondBlocked = await WaitForLockWaitAsync();
        gate.Release();
        var results = await Task.WhenAll(first, second).WaitAsync(GuardGate.Timeout);

        secondBlocked.Should().BeTrue("the second delivery waits on the first one's uncommitted key instead of running");
        results.Should().OnlyContain(run => run.Count == 1 && run[0].IsSuccess,
            "the primary-key conflict is absorbed: the second delivery is skipped, not failed");
        gate.Entered.Should().Be(1, "the handler body runs once");
        (await GuardSideEffects.ReadAsync(_database)).Should().Equal((evt.EventId, GatedSideEffectChargeHandler.Name));
        (await GuardSideEffects.ReadKeysAsync(_database)).Should().Equal((GatedSideEffectChargeHandler.Name, evt.EventId));
    }

    [Fact]
    public async Task Each_consumer_of_the_same_event_runs_once_with_its_own_key()
    {
        var journal = new DeliveryJournal();
        var outcome = new GuardOutcomeSwitch { Outcome = GuardOutcome.FailResult };
        using var host = CreateHost(services => services
            .AddSingleton(journal)
            .AddSingleton(outcome)
            .AddIntegrationEventHandler<RelayTestChargeRecorded, OtherSideEffectChargeHandler>()
            .AddIntegrationEventHandler<RelayTestChargeRecorded, SideEffectChargeHandler>());
        var evt = RelayTestEvents.NewChargeRecorded();
        var dispatcher = host.Services.GetRequiredService<IIntegrationEventDispatcher>();

        await dispatcher.DispatchAsync(evt, CancellationToken.None);
        outcome.Outcome = GuardOutcome.Succeed;
        var redelivered = await dispatcher.DispatchAsync(evt, CancellationToken.None);

        redelivered.Should().OnlyContain(result => result.IsSuccess);
        journal.Deliveries.Select(delivery => delivery.Consumer).Should().Equal(
            [OtherSideEffectChargeHandler.Name, SideEffectChargeHandler.Name, SideEffectChargeHandler.Name],
            "on redelivery only the consumer that failed does its work again");
        (await GuardSideEffects.ReadKeysAsync(_database)).Should().BeEquivalentTo(
            [(OtherSideEffectChargeHandler.Name, evt.EventId), (SideEffectChargeHandler.Name, evt.EventId)]);
        (await GuardSideEffects.ReadAsync(_database)).Should().HaveCount(2);
    }

    [Fact]
    public async Task Tracked_changes_left_pending_by_the_handler_are_saved_and_committed_with_the_key()
    {
        await _database.ExecuteAsync(TestBusinessRow.CreateTableSql);
        var eventId = Guid.CreateVersion7();
        var rowId = Guid.CreateVersion7();
        await using var context = CreateContextWithBusinessRows();
        var guard = CreateGuard(context);

        var result = await guard.RunOnceAsync("reconciliation.guard-test-tracked", eventId, _ =>
        {
            context.Add(new TestBusinessRow(rowId, "tracked"));
            return ValueTask.FromResult(Result.Success());
        }, CancellationToken.None);

        result.IsSuccess.Should().BeTrue();
        (await CountBusinessRowsAsync()).Should().Be(1, "the guard saves what the handler left pending");
        (await GuardSideEffects.ReadKeysAsync(_database)).Should().Equal(("reconciliation.guard-test-tracked", eventId));
        context.Database.CurrentTransaction.Should().BeNull("the guard's transaction is over");
    }

    [Fact]
    public async Task Tracked_changes_of_a_failing_handler_are_discarded()
    {
        await _database.ExecuteAsync(TestBusinessRow.CreateTableSql);
        var eventId = Guid.CreateVersion7();
        await using var context = CreateContextWithBusinessRows();
        var guard = CreateGuard(context);

        var result = await guard.RunOnceAsync("reconciliation.guard-test-tracked", eventId, _ =>
        {
            context.Add(new TestBusinessRow(Guid.CreateVersion7(), "tracked"));
            return ValueTask.FromResult(Result.Failure(Error.Unexpected(GuardOutcomeSwitch.ErrorCode, "failed")));
        }, CancellationToken.None);

        result.IsFailure.Should().BeTrue();
        result.Error.Code.Should().Be(GuardOutcomeSwitch.ErrorCode);
        context.ChangeTracker.Entries().Should().BeEmpty("nothing of the failed delivery is left to be saved later");
        await context.SaveChangesAsync();
        (await CountBusinessRowsAsync()).Should().Be(0);
        (await GuardSideEffects.ReadKeysAsync(_database)).Should().BeEmpty();
    }

    [Fact]
    public async Task A_failed_result_returned_after_the_token_is_cancelled_is_returned_and_the_tracker_is_cleared()
    {
        await _database.ExecuteAsync(TestBusinessRow.CreateTableSql);
        var eventId = Guid.CreateVersion7();
        await using var context = CreateContextWithBusinessRows();
        var guard = CreateGuard(context);
        using var cancellation = new CancellationTokenSource();

        var result = await guard.RunOnceAsync("reconciliation.guard-test-tracked", eventId, async _ =>
        {
            context.Add(new TestBusinessRow(Guid.CreateVersion7(), "tracked"));
            await cancellation.CancelAsync();
            return Result.Failure(Error.Unexpected(GuardOutcomeSwitch.ErrorCode, "failed while cancelling"));
        }, cancellation.Token);

        result.IsFailure.Should().BeTrue("the handler's own failure is the outcome, not a cancellation");
        result.Error.Code.Should().Be(GuardOutcomeSwitch.ErrorCode);
        context.ChangeTracker.Entries().Should().BeEmpty();
        context.Database.CurrentTransaction.Should().BeNull("the transaction is rolled back");
        (await CountBusinessRowsAsync()).Should().Be(0);
        (await GuardSideEffects.ReadKeysAsync(_database)).Should().BeEmpty();
    }

    [Fact]
    public async Task Rejects_a_blank_consumer_name_and_a_null_handler()
    {
        await using var context = CreateContextWithBusinessRows();
        var guard = CreateGuard(context);

        var blank = () => guard.RunOnceAsync(" ", Guid.CreateVersion7(), _ => ValueTask.FromResult(Result.Success()), CancellationToken.None);
        var noHandler = () => guard.RunOnceAsync("reconciliation.x", Guid.CreateVersion7(), null!, CancellationToken.None);

        await blank.Should().ThrowAsync<ArgumentException>();
        await noHandler.Should().ThrowAsync<ArgumentNullException>();
    }

    private RelayTestHost CreateHost(Action<IServiceCollection> configureServices) =>
        RelayTestHost.Create(_database.ConnectionString, configureServices);

    private static EfCoreConsumerExecution CreateGuard(CotejoDbContext context) =>
        new(context, new FixedTimeProvider(RelayTestHost.ClockNow), NullLogger<EfCoreConsumerExecution>.Instance);

    // Same provider options as AddData (history in schema messaging, retrying strategy like Aspire),
    // plus the test-only business table in the model.
    private CotejoDbContext CreateContextWithBusinessRows() =>
        new(new DbContextOptionsBuilder<CotejoDbContext>()
            .UseNpgsql(_database.ConnectionString, npgsql =>
            {
                CotejoDbContextOptions.ConfigureNpgsql(npgsql);
                npgsql.EnableRetryOnFailure();
            })
            .ReplaceService<IModelCustomizer, TestBusinessModelCustomizer>()
            .Options);

    private async Task<long> CountBusinessRowsAsync() =>
        (await _database.QueryAsync(
            $"SELECT count(*) FROM {TestBusinessRow.Schema}.{TestBusinessRow.Table}",
            reader => reader.GetInt64(0)))[0];

    // True once a session of this database waits for a lock (the second delivery's conflicting insert).
    private async Task<bool> WaitForLockWaitAsync()
    {
        var deadline = DateTime.UtcNow + TimeSpan.FromSeconds(10);
        while (DateTime.UtcNow < deadline)
        {
            var waiting = await _database.QueryAsync(
                """
                SELECT count(*) FROM pg_locks l
                JOIN pg_stat_activity a ON a.pid = l.pid
                WHERE NOT l.granted AND a.datname = current_database()
                """,
                reader => reader.GetInt64(0));
            if (waiting[0] > 0)
            {
                return true;
            }

            await Task.Delay(50);
        }

        return false;
    }
}
