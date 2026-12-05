using System.Diagnostics.Metrics;

namespace Cotejo.Data.Messaging;

/// <summary>
/// Owns the <c>Cotejo.Outbox</c> meter (ADR-0010 sections 6 and 8). The meter comes from
/// <see cref="IMeterFactory"/>, so tests get isolated meters. Counters are tagged with
/// <c>messaging.destination.name</c>, whose value must be a registered event type name (closed set).
/// </summary>
/// <remarks>
/// The pending gauge never touches the database: its callback reads a field the relay refreshes with
/// <see cref="SetPending"/> after each batch. Until the relay has counted once, the gauge reports nothing.
/// </remarks>
public sealed class OutboxMetrics
{
    private const long NotCounted = -1;

    private readonly Counter<long> _published;
    private readonly Counter<long> _failed;
    private readonly Counter<long> _deadLettered;
    private long _pending = NotCounted;

    public OutboxMetrics(IMeterFactory meterFactory)
    {
        ArgumentNullException.ThrowIfNull(meterFactory);

        var meter = meterFactory.Create(OutboxTelemetry.MeterName);
        _published = meter.CreateCounter<long>(
            OutboxTelemetry.PublishedInstrumentName,
            unit: "{message}",
            description: "Outbox messages delivered to every handler and marked processed.");
        _failed = meter.CreateCounter<long>(
            OutboxTelemetry.FailedInstrumentName,
            unit: "{message}",
            description: "Failed outbox delivery attempts, including the attempt that dead-letters the message.");
        _deadLettered = meter.CreateCounter<long>(
            OutboxTelemetry.DeadLetteredInstrumentName,
            unit: "{message}",
            description: "Outbox messages dead-lettered and never claimed again.");
        meter.CreateObservableGauge(
            OutboxTelemetry.PendingInstrumentName,
            ObservePending,
            unit: "{message}",
            description: "Outbox messages not yet processed or dead-lettered, as counted by the relay on its last batch.");
    }

    /// <summary>Records one processed message. <paramref name="eventType"/> must come from the registry's closed set.</summary>
    public void RecordPublished(string eventType) => _published.Add(1, Tag(eventType));

    /// <summary>Records one failed delivery attempt. <paramref name="eventType"/> must come from the registry's closed set.</summary>
    public void RecordFailed(string eventType) => _failed.Add(1, Tag(eventType));

    /// <summary>Records one dead-lettered message. <paramref name="eventType"/> must come from the registry's closed set.</summary>
    public void RecordDeadLettered(string eventType) => _deadLettered.Add(1, Tag(eventType));

    /// <summary>Caches the pending count the relay just read, for the gauge.</summary>
    public void SetPending(long pending) => Volatile.Write(ref _pending, pending);

    private IEnumerable<Measurement<long>> ObservePending()
    {
        var pending = Volatile.Read(ref _pending);
        return pending < 0 ? [] : [new Measurement<long>(pending)];
    }

    private static KeyValuePair<string, object?> Tag(string eventType) => new(OutboxTelemetry.DestinationTagName, eventType);
}
