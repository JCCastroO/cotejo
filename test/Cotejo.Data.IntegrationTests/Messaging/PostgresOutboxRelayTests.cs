using Cotejo.Application.Abstractions.Messaging;
using Cotejo.Application.Ledger.IntegrationEvents;
using Cotejo.Data.IntegrationTests.Infrastructure;
using Cotejo.Data.IntegrationTests.Messaging.Fixtures;
using Cotejo.Data.Messaging;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace Cotejo.Data.IntegrationTests.Messaging;

/// <summary>
/// Task #31: <see cref="PostgresOutboxRelay"/> claims due outbox rows with <c>FOR UPDATE SKIP LOCKED</c>,
/// dispatches them and marks them processed. Each test migrates a fresh database of the shared
/// PostgreSQL container and composes the relay through <c>AddData()</c> (<see cref="RelayTestHost"/>).
/// </summary>
[Collection(PostgreSqlCollection.Name)]
public sealed class PostgresOutboxRelayTests(PostgreSqlFixture postgres) : IAsyncLifetime
{
    private MigratedDatabase _database = null!;

    public async Task InitializeAsync() => _database = await MigratedDatabase.CreateAsync(postgres.ConnectionString, "outbox_relay");

    public async Task DisposeAsync() => await _database.DisposeAsync();

    [Fact]
    public void Default_batch_size_is_20()
    {
        new OutboxRelayOptions().BatchSize.Should().Be(20);
        OutboxRelayOptions.DefaultBatchSize.Should().Be(20);
    }

    [Fact]
    public async Task Delivers_each_due_message_through_the_registry_and_dispatcher_and_marks_it_processed()
    {
        var journal = new DeliveryJournal();
        using var host = CreateHost(services => services
            .AddSingleton(journal)
            .AddIntegrationEventHandler<RelayTestChargeRecorded, CountingChargeHandler>());
        RelayTestChargeRecorded[] events = [NewEvent("ch_1", 10m), NewEvent("ch_2", 20m), NewEvent("ch_3", 30m)];
        await host.EnqueueAsync(events);

        var claimed = await host.Relay.ProcessBatchAsync(CancellationToken.None);

        claimed.Should().Be(3);
        var delivered = journal.EventsOf(CountingChargeHandler.Name);
        delivered.Should().BeEquivalentTo(events, "each message is deserialized into an equal event");
        delivered.Should().OnlyContain(evt => !events.Any(original => ReferenceEquals(original, evt)));
        var states = await _database.ReadOutboxStatesAsync();
        states.Should().HaveCount(3).And.OnlyContain(state => state.ProcessedAt == RelayTestHost.ClockNow && state.Attempts == 0);
        (await host.Relay.ProcessBatchAsync(CancellationToken.None)).Should().Be(0, "processed messages are not claimed again");
        journal.Deliveries.Should().HaveCount(3);
    }

    [Fact]
    public async Task Claims_at_most_the_configured_batch_size_in_id_order()
    {
        var journal = new DeliveryJournal();
        using var host = CreateHost(
            services => services
                .AddSingleton(journal)
                .AddIntegrationEventHandler<RelayTestChargeRecorded, CountingChargeHandler>(),
            batchSize: 3);
        await host.EnqueueAsync(Enumerable.Range(1, 5).Select(i => NewEvent($"ch_{i}", i)));
        var idsInIdOrder = (await _database.ReadOutboxStatesAsync()).Select(state => state.Id).ToList();

        var first = await host.Relay.ProcessBatchAsync(CancellationToken.None);

        first.Should().Be(3);
        journal.EventsOf(CountingChargeHandler.Name).Select(evt => evt.EventId).Should().Equal(idsInIdOrder.Take(3));
        (await host.Relay.ProcessBatchAsync(CancellationToken.None)).Should().Be(2);
        (await host.Relay.ProcessBatchAsync(CancellationToken.None)).Should().Be(0);
        journal.EventsOf(CountingChargeHandler.Name).Select(evt => evt.EventId).Should().Equal(idsInIdOrder);
    }

    [Fact]
    public async Task Uses_a_batch_of_20_when_no_batch_size_is_configured()
    {
        var journal = new DeliveryJournal();
        using var host = CreateHost(services => services
            .AddSingleton(journal)
            .AddIntegrationEventHandler<RelayTestChargeRecorded, CountingChargeHandler>());
        await host.EnqueueAsync(Enumerable.Range(1, 25).Select(i => NewEvent($"ch_{i}", i)));

        (await host.Relay.ProcessBatchAsync(CancellationToken.None)).Should().Be(20);
        (await host.Relay.ProcessBatchAsync(CancellationToken.None)).Should().Be(5);
    }

    [Fact]
    public async Task Does_not_claim_processed_dead_or_not_yet_due_messages()
    {
        var journal = new DeliveryJournal();
        using var host = CreateHost(services => services
            .AddSingleton(journal)
            .AddIntegrationEventHandler<RelayTestChargeRecorded, CountingChargeHandler>());
        RelayTestChargeRecorded processed = NewEvent("processed", 1m), dead = NewEvent("dead", 2m),
            notDue = NewEvent("not-due", 3m), due = NewEvent("due", 4m);
        await host.EnqueueAsync([processed, dead, notDue, due]);
        await _database.ExecuteAsync("UPDATE messaging.outbox_messages SET processed_at = now() WHERE id = $1", processed.EventId);
        await _database.ExecuteAsync("UPDATE messaging.outbox_messages SET dead_at = now() WHERE id = $1", dead.EventId);
        await _database.ExecuteAsync(
            "UPDATE messaging.outbox_messages SET next_attempt_at = now() + interval '1 hour' WHERE id = $1",
            notDue.EventId);

        var claimed = await host.Relay.ProcessBatchAsync(CancellationToken.None);

        claimed.Should().Be(1);
        journal.EventsOf(CountingChargeHandler.Name).Should().Equal(due);
    }

    [Fact]
    public async Task Sets_processed_at_only_when_every_handler_succeeded()
    {
        var journal = new DeliveryJournal();
        var failureSwitch = new FailureSwitch { Fail = true };
        using var host = CreateHost(services => services
            .AddSingleton(journal)
            .AddSingleton(failureSwitch)
            .AddIntegrationEventHandler<RelayTestChargeRecorded, SwitchableChargeHandler>()
            .AddIntegrationEventHandler<RelayTestChargeRecorded, CountingChargeHandler>());
        var evt = NewEvent("ch_1", 10m);
        await host.EnqueueAsync([evt]);

        (await host.Relay.ProcessBatchAsync(CancellationToken.None)).Should().Be(1);

        journal.Deliveries.Select(delivery => delivery.Consumer).Should()
            .Equal([SwitchableChargeHandler.Name, CountingChargeHandler.Name], "a failing handler does not stop the others");
        var failed = (await _database.ReadOutboxStatesAsync()).Should().ContainSingle().Subject;
        failed.ProcessedAt.Should().BeNull();
        failed.Attempts.Should().Be(1);
        failed.LastError.Should().Contain(SwitchableChargeHandler.Name).And.Contain(FailureSwitch.ErrorCode);
        host.Logs.Entries.Should().Contain(entry =>
            entry.Category == typeof(PostgresOutboxRelay).FullName
            && entry.Level == LogLevel.Warning
            && entry.Message.Contains(SwitchableChargeHandler.Name, StringComparison.Ordinal)
            && entry.Message.Contains(evt.EventId.ToString(), StringComparison.Ordinal));

        failureSwitch.Fail = false;
        (await host.Relay.ProcessBatchAsync(CancellationToken.None)).Should().Be(1, "an unprocessed message is claimed again");

        var processed = (await _database.ReadOutboxStatesAsync()).Should().ContainSingle().Subject;
        processed.ProcessedAt.Should().Be(RelayTestHost.ClockNow);
        journal.Deliveries.Select(delivery => delivery.Consumer).Should().Equal(
            [SwitchableChargeHandler.Name, CountingChargeHandler.Name, SwitchableChargeHandler.Name],
            "on redelivery the consumer guard (task #32) skips the handler that already succeeded");
    }

    [Theory]
    [InlineData("ledger.relay-test-unknown.v1", """{"eventId":"0193a5c0-0000-7000-8000-000000000001"}""", IntegrationEventRegistry.UnknownTypeCode)]
    [InlineData(RelayTestEvents.ChargeRecordedName, """{"chargeId":42}""", IntegrationEventRegistry.InvalidPayloadCode)]
    public async Task Unknown_type_or_undeserializable_payload_is_logged_as_an_error_and_dead_lettered_immediately(
        string type,
        string payload,
        string expectedErrorCode)
    {
        var journal = new DeliveryJournal();
        using var host = CreateHost(services => services
            .AddSingleton(journal)
            .AddIntegrationEventHandler<RelayTestChargeRecorded, CountingChargeHandler>());
        var badId = Guid.CreateVersion7();
        await _database.ExecuteAsync(
            """
            INSERT INTO messaging.outbox_messages (id, tenant_id, aggregate_type, aggregate_id, type, payload, created_at)
            VALUES ($1, $2, 'Charge', $3, $4, $5::jsonb, now())
            """,
            badId,
            Guid.NewGuid(),
            Guid.NewGuid(),
            type,
            payload);
        var good = NewEvent("ch_ok", 1m);
        await host.EnqueueAsync([good]);

        var claimed = await host.Relay.ProcessBatchAsync(CancellationToken.None);

        claimed.Should().Be(2);
        journal.EventsOf(CountingChargeHandler.Name).Should().Equal(good);
        var states = await _database.ReadOutboxStatesAsync();
        var bad = states.Single(state => state.Id == badId);
        bad.ProcessedAt.Should().BeNull();
        bad.Attempts.Should().Be(1);
        bad.DeadAt.Should().Be(RelayTestHost.ClockNow, "retrying cannot fix an unknown type or a bad payload (task #33)");
        bad.LastError.Should().StartWith(expectedErrorCode);
        states.Single(state => state.Id == good.EventId).ProcessedAt.Should().NotBeNull("one bad message does not block the batch");
        host.Logs.Entries.Should().Contain(entry =>
            entry.Category == typeof(PostgresOutboxRelay).FullName
            && entry.Level == LogLevel.Error
            && entry.Message.Contains(badId.ToString(), StringComparison.Ordinal)
            && entry.Message.Contains(expectedErrorCode, StringComparison.Ordinal)
            && entry.Message.Contains("dead-lettered", StringComparison.Ordinal));

        (await host.Relay.ProcessBatchAsync(CancellationToken.None)).Should().Be(0, "a dead message is never claimed again");
        (await _database.ReadOutboxStatesAsync()).Single(state => state.Id == badId).Attempts.Should().Be(1);
    }

    [Fact]
    public async Task Handlers_run_on_their_own_scoped_DbContext_not_on_the_claim_connection()
    {
        await _database.ExecuteAsync(DbContextProbeHandler.CreateTableSql);
        var probes = new DbContextProbeJournal();
        using var host = CreateHost(services => services
            .AddSingleton(probes)
            .AddIntegrationEventHandler<RelayTestChargeRecorded, FirstDbContextProbeHandler>()
            .AddIntegrationEventHandler<RelayTestChargeRecorded, SecondDbContextProbeHandler>());
        var evt = NewEvent("ch_1", 10m);
        await host.EnqueueAsync([evt]);

        (await host.Relay.ProcessBatchAsync(CancellationToken.None)).Should().Be(1);

        probes.Probes.Should().HaveCount(2);
        probes.Probes.Should().OnlyContain(probe => probe.LockableOutboxRows == 0,
            "the claimed row is locked by the claim transaction, held by another connection during dispatch");
        probes.Probes.Should().OnlyContain(probe => probe.InTransaction,
            "each handler runs in the consumer guard's own transaction on its scoped context (task #32), not in the claim transaction");
        probes.Probes.Should().OnlyContain(probe => probe.ClaimTransactionId != 0, "the claim transaction holds the row lock during dispatch");
        probes.Probes.Should().OnlyContain(probe => probe.HandlerTransactionId != probe.ClaimTransactionId,
            "the handler's transaction is not the relay's claim transaction");
        probes.Probes[0].DbContextId.Should().NotBe(probes.Probes[1].DbContextId, "each handler leases its own context in its own scope");
        var writes = await _database.QueryAsync(
            "SELECT consumer FROM relay_tests.probe_writes WHERE event_id = '" + evt.EventId + "'",
            reader => reader.GetString(0));
        writes.Should().BeEquivalentTo([FirstDbContextProbeHandler.Name, SecondDbContextProbeHandler.Name]);
        (await _database.ReadOutboxStatesAsync()).Should().ContainSingle().Which.ProcessedAt.Should().NotBeNull();
    }

    [Fact]
    public async Task Cancelled_batch_leaves_messages_unprocessed()
    {
        var journal = new DeliveryJournal();
        using var host = CreateHost(services => services
            .AddSingleton(journal)
            .AddIntegrationEventHandler<RelayTestChargeRecorded, CountingChargeHandler>());
        await host.EnqueueAsync([NewEvent("ch_1", 10m)]);
        using var cancellation = new CancellationTokenSource();
        await cancellation.CancelAsync();

        var act = () => host.Relay.ProcessBatchAsync(cancellation.Token);

        await act.Should().ThrowAsync<OperationCanceledException>();
        journal.Deliveries.Should().BeEmpty();
        (await _database.ReadOutboxStatesAsync()).Should().ContainSingle().Which.ProcessedAt.Should().BeNull();
    }

    [Fact]
    public async Task Handlers_run_with_the_tenant_of_the_event_and_the_relay_logs_no_tenant_id()
    {
        var journal = new TenantProbeJournal();
        using var host = CreateHost(services => services
            .AddSingleton(journal)
            .AddIntegrationEventHandler<RelayTestChargeRecorded, TenantProbeChargeHandler>());
        var first = NewEvent("ch_1", 10m);
        var second = NewEvent("ch_2", 20m);
        await host.EnqueueAsync([first, second]);

        (await host.Relay.ProcessBatchAsync(CancellationToken.None)).Should().Be(2);

        journal.Tenants.Should().BeEquivalentTo([first.TenantId, second.TenantId]);
        var logged = string.Join('\n', host.Logs.Entries.Select(entry =>
            entry.Message + " " + string.Join(' ', entry.Properties.Values)));
        logged.Should().NotContain(first.TenantId.ToString()).And.NotContain(second.TenantId.ToString());
    }

    private RelayTestHost CreateHost(Action<IServiceCollection>? configureServices = null, int? batchSize = null) =>
        RelayTestHost.Create(_database.ConnectionString, configureServices, batchSize);

    private static RelayTestChargeRecorded NewEvent(string chargeId, decimal amount) =>
        RelayTestEvents.NewChargeRecorded(chargeId, amount);
}
