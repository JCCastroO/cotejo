using System.Collections.Concurrent;
using System.Diagnostics;
using Cotejo.Application.Abstractions.Messaging;
using Cotejo.Application.Ledger.IntegrationEvents;
using Cotejo.Data.IntegrationTests.Infrastructure;
using Cotejo.Data.IntegrationTests.Messaging.Fixtures;
using Cotejo.Data.Messaging;
using Cotejo.Domain.Results;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace Cotejo.Data.IntegrationTests.Messaging;

/// <summary>
/// Task #34: each dispatch starts an activity of the <c>Cotejo.Outbox</c> source, parented by the stored
/// <c>traceparent</c> (a root activity when it is missing or invalid), so a trace spans producer, outbox
/// and consumer; the relay logs EventId, type and consumer as structured values; and the hosted service
/// delivers messages end to end.
/// </summary>
[Collection(PostgreSqlCollection.Name)]
public sealed class OutboxRelayTracingTests(PostgreSqlFixture postgres) : IAsyncLifetime
{
    private MigratedDatabase _database = null!;

    public async Task InitializeAsync() => _database = await MigratedDatabase.CreateAsync(postgres.ConnectionString, "outbox_tracing");

    public async Task DisposeAsync() => await _database.DisposeAsync();

    [Fact]
    public void Activity_source_is_named_Cotejo_Outbox()
    {
        OutboxTelemetry.ActivitySourceName.Should().Be("Cotejo.Outbox");
    }

    [Fact]
    public async Task A_dispatched_message_activity_continues_the_stored_trace_and_the_consumer_runs_inside_it()
    {
        using var listener = new OutboxActivityListener();
        var traces = new ConsumerTraceJournal();
        using var host = CreateHost(traces);
        var evt = RelayTestEvents.NewChargeRecorded("ch_traced");
        ActivityTraceId producerTraceId;
        ActivitySpanId producerSpanId;
        using (var producer = new Activity("test producer").SetIdFormat(ActivityIdFormat.W3C).Start())
        {
            producerTraceId = producer.TraceId;
            producerSpanId = producer.SpanId;
            await host.EnqueueAsync([evt]);
        }

        (await host.Relay.ProcessBatchAsync(CancellationToken.None)).Should().Be(1);

        var dispatch = listener.Single(evt.EventId);
        dispatch.TraceId.Should().Be(producerTraceId, "the activity is parented by the stored traceparent");
        dispatch.ParentSpanId.Should().Be(producerSpanId);
        dispatch.HasRemoteParent.Should().BeTrue();
        dispatch.Kind.Should().Be(ActivityKind.Consumer);
        dispatch.GetTagItem("messaging.destination.name").Should().Be(RelayTestEvents.ChargeRecordedName);
        traces.Seen.Should().ContainSingle().Which.Should().Be((dispatch.TraceId, dispatch.SpanId), "the consumer runs inside the dispatch activity");
    }

    [Fact]
    public async Task A_message_without_traceparent_starts_a_root_activity_even_under_an_ambient_one()
    {
        using var listener = new OutboxActivityListener();
        using var host = CreateHost(new ConsumerTraceJournal());
        var evt = RelayTestEvents.NewChargeRecorded("ch_untraced");
        await host.EnqueueAsync([evt]);
        (await _database.QueryAsync("SELECT traceparent FROM messaging.outbox_messages", reader => reader.IsDBNull(0)))
            .Should().Equal([true], "no activity was current when the event was enqueued");

        using (var ambient = new Activity("test ambient").SetIdFormat(ActivityIdFormat.W3C).Start())
        {
            (await host.Relay.ProcessBatchAsync(CancellationToken.None)).Should().Be(1);

            var dispatch = listener.Single(evt.EventId);
            AssertRoot(dispatch, ambient);
        }
    }

    [Fact]
    public async Task A_message_with_an_invalid_traceparent_starts_a_root_activity_and_is_still_delivered()
    {
        using var listener = new OutboxActivityListener();
        var traces = new ConsumerTraceJournal();
        using var host = CreateHost(traces);
        var evt = RelayTestEvents.NewChargeRecorded("ch_bad_trace");
        await host.EnqueueAsync([evt]);
        await _database.ExecuteAsync("UPDATE messaging.outbox_messages SET traceparent = 'not-a-traceparent' WHERE id = $1", evt.EventId);

        using (var ambient = new Activity("test ambient").SetIdFormat(ActivityIdFormat.W3C).Start())
        {
            (await host.Relay.ProcessBatchAsync(CancellationToken.None)).Should().Be(1);

            AssertRoot(listener.Single(evt.EventId), ambient);
        }

        traces.Seen.Should().ContainSingle();
        (await _database.ReadOutboxStatesAsync()).Single().ProcessedAt.Should().NotBeNull();
    }

    [Fact]
    public async Task Relay_logs_EventId_type_and_consumer_as_structured_values()
    {
        using var host = CreateHost(new ConsumerTraceJournal());
        var evt = RelayTestEvents.NewChargeRecorded("ch_logged");
        await host.EnqueueAsync([evt]);

        await host.Relay.ProcessBatchAsync(CancellationToken.None);

        host.Logs.Entries.Should().Contain(entry =>
            entry.Category == typeof(PostgresOutboxRelay).FullName
            && Equals(entry.Properties.GetValueOrDefault("EventId"), evt.EventId)
            && Equals(entry.Properties.GetValueOrDefault("EventType"), RelayTestEvents.ChargeRecordedName)
            && Equals(entry.Properties.GetValueOrDefault("ConsumerName"), TraceRecordingChargeHandler.Name));
    }

    [Fact]
    public async Task Hosted_service_delivers_enqueued_messages_and_stops_cleanly()
    {
        var traces = new ConsumerTraceJournal();
        using var host = RelayTestHost.Create(
            _database.ConnectionString,
            services => services
                .AddSingleton(traces)
                .AddIntegrationEventHandler<RelayTestChargeRecorded, TraceRecordingChargeHandler>(),
            extraSettings: new Dictionary<string, string?>
            {
                ["Outbox:Relay:Enabled"] = "true",
                ["Outbox:Relay:PollingInterval"] = "00:00:00.050",
            },
            configureBuilder: builder => builder.AddOutboxRelay());
        var service = host.Services.GetServices<IHostedService>().OfType<OutboxRelayHostedService>().Single();

        await host.Host.StartAsync();
        RelayTestChargeRecorded[] events = [RelayTestEvents.NewChargeRecorded("ch_a"), RelayTestEvents.NewChargeRecorded("ch_b")];
        await host.EnqueueAsync(events);

        using (var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(30)))
        {
            while ((await _database.ReadOutboxStatesAsync()).Any(state => state.ProcessedAt is null))
            {
                await Task.Delay(50, timeout.Token);
            }
        }

        await host.Host.StopAsync();

        traces.Seen.Should().HaveCount(2);
        service.ExecuteTask!.IsCompletedSuccessfully.Should().BeTrue();
        host.Logs.Entries.Should().NotContain(entry => entry.Level >= LogLevel.Error);
    }

    private static void AssertRoot(Activity dispatch, Activity ambient)
    {
        dispatch.Parent.Should().BeNull();
        dispatch.ParentSpanId.Should().Be(default(ActivitySpanId), "a missing or invalid traceparent starts a root activity");
        dispatch.TraceId.Should().NotBe(ambient.TraceId, "the relay's ambient activity is not the producer");
    }

    private RelayTestHost CreateHost(ConsumerTraceJournal traces) =>
        RelayTestHost.Create(_database.ConnectionString, services => services
            .AddSingleton(traces)
            .AddIntegrationEventHandler<RelayTestChargeRecorded, TraceRecordingChargeHandler>());

    /// <summary>Collects the stopped activities of the <c>Cotejo.Outbox</c> source.</summary>
    private sealed class OutboxActivityListener : IDisposable
    {
        private readonly ConcurrentQueue<Activity> _stopped = new();
        private readonly ActivityListener _listener;

        public OutboxActivityListener()
        {
            _listener = new ActivityListener
            {
                ShouldListenTo = source => source.Name == "Cotejo.Outbox",
                Sample = (ref ActivityCreationOptions<ActivityContext> _) => ActivitySamplingResult.AllDataAndRecorded,
                ActivityStopped = _stopped.Enqueue,
            };
            ActivitySource.AddActivityListener(_listener);
        }

        /// <summary>The single dispatch activity of the message; other tests may dispatch their own in parallel.</summary>
        public Activity Single(Guid messageId) =>
            _stopped.Should().ContainSingle(activity => Equals(activity.GetTagItem("messaging.message.id"), messageId.ToString())).Subject;

        public void Dispose() => _listener.Dispose();
    }
}

/// <summary>Singleton journal of the trace and span ids current while <see cref="TraceRecordingChargeHandler"/> ran.</summary>
public sealed class ConsumerTraceJournal
{
    private readonly ConcurrentQueue<(ActivityTraceId TraceId, ActivitySpanId SpanId)> _seen = new();

    public IReadOnlyList<(ActivityTraceId TraceId, ActivitySpanId SpanId)> Seen => [.. _seen];

    public void Record(Activity? current) => _seen.Enqueue((current?.TraceId ?? default, current?.SpanId ?? default));
}

/// <summary>Records <see cref="Activity.Current"/> and succeeds.</summary>
public sealed class TraceRecordingChargeHandler(ConsumerTraceJournal journal) : IIntegrationEventHandler<RelayTestChargeRecorded>
{
    public const string Name = "reconciliation.relay-test-trace-charge";

    public string ConsumerName => Name;

    public ValueTask<Result> HandleAsync(RelayTestChargeRecorded integrationEvent, CancellationToken cancellationToken)
    {
        journal.Record(Activity.Current);
        return ValueTask.FromResult(Result.Success());
    }
}
