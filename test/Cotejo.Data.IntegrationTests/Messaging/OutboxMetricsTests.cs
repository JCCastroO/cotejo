using System.Diagnostics.Metrics;
using Cotejo.Application.Abstractions.Messaging;
using Cotejo.Application.Ledger.IntegrationEvents;
using Cotejo.Data.IntegrationTests.Infrastructure;
using Cotejo.Data.IntegrationTests.Messaging.Fixtures;
using Cotejo.Data.Messaging;
using Microsoft.Extensions.DependencyInjection;

namespace Cotejo.Data.IntegrationTests.Messaging;

/// <summary>
/// Task #70: the <c>Cotejo.Outbox</c> meter (ADR-0010 section 8). Counters are tagged with the event type
/// name only; the pending gauge reports the count the relay cached on its last batch.
/// </summary>
[Collection(PostgreSqlCollection.Name)]
public sealed class OutboxMetricsTests(PostgreSqlFixture postgres) : IAsyncLifetime
{
    private const string DestinationTag = "messaging.destination.name";

    private MigratedDatabase _database = null!;
    private TestMeterFactory _factory = null!;
    private MeterListener _listener = null!;
    private readonly List<(string Instrument, long Value, Dictionary<string, object?> Tags)> _measurements = [];
    private readonly List<string> _instruments = [];

    public async Task InitializeAsync()
    {
        _database = await MigratedDatabase.CreateAsync(postgres.ConnectionString, "outbox_metrics");
        _factory = new TestMeterFactory();
        _listener = new MeterListener
        {
            InstrumentPublished = (instrument, listener) =>
            {
                if (instrument.Meter.Name == OutboxTelemetry.MeterName && ReferenceEquals(instrument.Meter.Scope, _factory))
                {
                    lock (_instruments)
                    {
                        _instruments.Add(instrument.Name);
                    }

                    listener.EnableMeasurementEvents(instrument);
                }
            },
        };
        _listener.SetMeasurementEventCallback<long>((instrument, value, tags, _) =>
        {
            var copy = tags.ToArray().ToDictionary(tag => tag.Key, tag => tag.Value);
            lock (_measurements)
            {
                _measurements.Add((instrument.Name, value, copy));
            }
        });
        _listener.Start();
    }

    public async Task DisposeAsync()
    {
        _listener.Dispose();
        _factory.Dispose();
        await _database.DisposeAsync();
    }

    [Fact]
    public void The_meter_is_named_Cotejo_Outbox()
    {
        OutboxTelemetry.MeterName.Should().Be("Cotejo.Outbox");
    }

    [Fact]
    public void The_meter_publishes_the_three_counters_and_the_pending_gauge_and_nothing_else()
    {
        using var host = CreateHost();
        _ = host.Services.GetRequiredService<OutboxMetrics>();

        _instruments.Should().BeEquivalentTo(
            "cotejo.outbox.messages.published",
            "cotejo.outbox.messages.failed",
            "cotejo.outbox.messages.dead_lettered",
            "cotejo.outbox.messages.pending");
    }

    [Fact]
    public async Task A_processed_message_increments_published_tagged_with_its_event_type()
    {
        var journal = new DeliveryJournal();
        using var host = CreateHost(services => services
            .AddSingleton(journal)
            .AddIntegrationEventHandler<RelayTestChargeRecorded, CountingChargeHandler>());
        await host.EnqueueAsync([NewEvent("ch_1"), NewEvent("ch_2")]);

        await host.Relay.ProcessBatchAsync(CancellationToken.None);

        var published = Measurements("cotejo.outbox.messages.published");
        published.Should().HaveCount(2).And.OnlyContain(m => m.Value == 1);
        published.Select(m => m.Tags[DestinationTag]).Should().OnlyContain(v => (string?)v == RelayTestEvents.ChargeRecordedName);
        published.SelectMany(m => m.Tags.Keys).Distinct().Should().Equal(DestinationTag);
        Measurements("cotejo.outbox.messages.failed").Should().BeEmpty();
        Measurements("cotejo.outbox.messages.dead_lettered").Should().BeEmpty();
    }

    [Fact]
    public async Task A_failed_attempt_increments_failed_and_the_last_attempt_also_increments_dead_lettered()
    {
        var settings = new ThrowingChargeSettings { FailingChargeIds = { "ch_fail" } };
        using var host = CreateHost(
            services => services
                .AddSingleton(new DeliveryJournal())
                .AddSingleton(settings)
                .AddIntegrationEventHandler<RelayTestChargeRecorded, ThrowingChargeHandler>(),
            maxAttempts: 2);
        await host.EnqueueAsync([NewEvent("ch_fail")]);

        await host.Relay.ProcessBatchAsync(CancellationToken.None);
        Measurements("cotejo.outbox.messages.failed").Should().ContainSingle();
        Measurements("cotejo.outbox.messages.dead_lettered").Should().BeEmpty("one attempt is left");

        await host.Relay.ProcessBatchAsync(CancellationToken.None);
        var failed = Measurements("cotejo.outbox.messages.failed");
        failed.Should().HaveCount(2);
        var dead = Measurements("cotejo.outbox.messages.dead_lettered").Should().ContainSingle().Subject;
        dead.Tags[DestinationTag].Should().Be(RelayTestEvents.ChargeRecordedName);
        Measurements("cotejo.outbox.messages.published").Should().BeEmpty();
    }

    [Fact]
    public async Task A_type_outside_the_registry_is_tagged_unknown_never_with_the_stored_text()
    {
        using var host = CreateHost(services => services
            .AddSingleton(new DeliveryJournal())
            .AddIntegrationEventHandler<RelayTestChargeRecorded, CountingChargeHandler>());
        const string Planted = "ledger.planted-attacker-value.v1";
        await _database.ExecuteAsync(
            """
            INSERT INTO messaging.outbox_messages (id, tenant_id, aggregate_type, aggregate_id, type, payload, created_at)
            VALUES ($1, $2, 'Charge', $3, $4, '{}'::jsonb, now())
            """,
            Guid.CreateVersion7(),
            Guid.NewGuid(),
            Guid.NewGuid(),
            Planted);

        await host.Relay.ProcessBatchAsync(CancellationToken.None);

        var dead = Measurements("cotejo.outbox.messages.dead_lettered").Should().ContainSingle().Subject;
        dead.Tags[DestinationTag].Should().Be(OutboxTelemetry.UnknownEventType);
        Measurements("cotejo.outbox.messages.failed").Should().ContainSingle()
            .Which.Tags[DestinationTag].Should().Be(OutboxTelemetry.UnknownEventType);
        _measurements.SelectMany(m => m.Tags.Values).Should().NotContain(v => (string?)v == Planted);
    }

    [Fact]
    public async Task The_pending_gauge_reports_nothing_before_the_first_batch_then_the_count_cached_by_the_relay()
    {
        var settings = new ThrowingChargeSettings { FailingChargeIds = { "ch_fail_1", "ch_fail_2", "ch_fail_3" } };
        using var host = CreateHost(services => services
            .AddSingleton(new DeliveryJournal())
            .AddSingleton(settings)
            .AddIntegrationEventHandler<RelayTestChargeRecorded, ThrowingChargeHandler>());
        _ = host.Services.GetRequiredService<OutboxMetrics>();

        _listener.RecordObservableInstruments();
        Measurements("cotejo.outbox.messages.pending").Should().BeEmpty("the relay has not counted yet");

        await host.EnqueueAsync([NewEvent("ch_fail_1"), NewEvent("ch_fail_2")]);
        await host.Relay.ProcessBatchAsync(CancellationToken.None);
        _listener.RecordObservableInstruments();
        Measurements("cotejo.outbox.messages.pending").Should().ContainSingle().Which.Value.Should().Be(
            2, "both messages failed once and are still pending");

        // A third row arrives; no batch ran, so a callback that queried the database would now say 3.
        await host.EnqueueAsync([NewEvent("ch_fail_3")]);
        _measurements.Clear();
        _listener.RecordObservableInstruments();
        Measurements("cotejo.outbox.messages.pending").Should().ContainSingle().Which.Value.Should().Be(
            2, "the gauge reads the value cached on the last batch and never queries");

        await host.Relay.ProcessBatchAsync(CancellationToken.None);
        _measurements.Clear();
        _listener.RecordObservableInstruments();
        Measurements("cotejo.outbox.messages.pending").Should().ContainSingle().Which.Value.Should().Be(3);
    }

    [Fact]
    public async Task Processed_and_dead_lettered_messages_are_not_pending()
    {
        var settings = new ThrowingChargeSettings { FailingChargeIds = { "ch_fail" } };
        using var host = CreateHost(
            services => services
                .AddSingleton(new DeliveryJournal())
                .AddSingleton(settings)
                .AddIntegrationEventHandler<RelayTestChargeRecorded, ThrowingChargeHandler>(),
            maxAttempts: 1);
        await host.EnqueueAsync([NewEvent("ch_ok"), NewEvent("ch_fail")]);

        await host.Relay.ProcessBatchAsync(CancellationToken.None);

        _listener.RecordObservableInstruments();
        Measurements("cotejo.outbox.messages.pending").Should().ContainSingle().Which.Value.Should().Be(0);
    }

    private List<(string Instrument, long Value, Dictionary<string, object?> Tags)> Measurements(string instrument)
    {
        lock (_measurements)
        {
            return _measurements.Where(m => m.Instrument == instrument).ToList();
        }
    }

    private RelayTestHost CreateHost(Action<IServiceCollection>? configureServices = null, int? maxAttempts = null) =>
        RelayTestHost.Create(
            _database.ConnectionString,
            services =>
            {
                services.AddSingleton<IMeterFactory>(_factory);
                configureServices?.Invoke(services);
            },
            maxAttempts: maxAttempts);

    private static RelayTestChargeRecorded NewEvent(string chargeId) => RelayTestEvents.NewChargeRecorded(chargeId, 1m);
}
