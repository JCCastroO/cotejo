using Cotejo.Application.Abstractions.Messaging;
using Cotejo.Application.Ledger.IntegrationEvents;
using Cotejo.Data.IntegrationTests.Infrastructure;
using Cotejo.Data.IntegrationTests.Messaging.Fixtures;
using Cotejo.Data.Messaging;
using Microsoft.Extensions.DependencyInjection;

namespace Cotejo.Data.IntegrationTests.Messaging;

/// <summary>
/// Task #31: two <see cref="PostgresOutboxRelay"/> instances (two hosts, as two Api instances would be)
/// drain the same outbox concurrently; <c>FOR UPDATE SKIP LOCKED</c> keeps them from claiming the same
/// message.
/// </summary>
[Collection(PostgreSqlCollection.Name)]
public sealed class PostgresOutboxRelayConcurrencyTests(PostgreSqlFixture postgres) : IAsyncLifetime
{
    private const int MessageCount = 50;

    private MigratedDatabase _database = null!;

    public async Task InitializeAsync() => _database = await MigratedDatabase.CreateAsync(postgres.ConnectionString, "outbox_relay_concurrency");

    public async Task DisposeAsync() => await _database.DisposeAsync();

    [Fact]
    public async Task Two_relays_running_concurrently_handle_each_of_50_messages_exactly_once()
    {
        var gate = new OverlapGate();
        void Configure(IServiceCollection services) => services
            .AddSingleton(gate)
            .AddIntegrationEventHandler<RelayTestChargeRecorded, GatedChargeHandler>();
        using var first = RelayTestHost.Create(_database.ConnectionString, Configure);
        using var second = RelayTestHost.Create(_database.ConnectionString, Configure);
        var events = Enumerable.Range(1, MessageCount).Select(i => RelayTestEvents.NewChargeRecorded($"ch_{i}", i)).ToList();
        await first.EnqueueAsync(events);
        first.Relay.Should().NotBeSameAs(second.Relay);

        var claimed = await Task.WhenAll(
            Task.Run(() => first.DrainAsync()),
            Task.Run(() => second.DrainAsync()));

        gate.Overlapped.Should().BeTrue(
            "the second relay claims and dispatches other rows while the first holds its batch, instead of waiting on its locks");
        claimed.Should().OnlyContain(count => count > 0, "both relays claimed messages");
        claimed.Sum().Should().Be(MessageCount, "no message is claimed by both relays");
        gate.HandledCount.Keys.Should().BeEquivalentTo(events.Select(evt => evt.EventId));
        gate.HandledCount.Values.Should().OnlyContain(count => count == 1, "each message is handled exactly once");
        (await _database.ReadOutboxStatesAsync()).Should().HaveCount(MessageCount)
            .And.OnlyContain(state => state.ProcessedAt != null);
    }
}
