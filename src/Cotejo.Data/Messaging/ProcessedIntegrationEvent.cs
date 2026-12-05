namespace Cotejo.Data.Messaging;

/// <summary>
/// One row of <c>messaging.processed_integration_events</c> (ADR-0008 sections 4 and 6, task #32): the
/// consumer named <see cref="ConsumerName"/> processed the integration event <see cref="EventId"/>. A Data
/// persistence type, not a Domain entity; mapped by <see cref="ProcessedIntegrationEventConfiguration"/>.
/// </summary>
/// <remarks>
/// Rows are written only by <see cref="EfCoreConsumerExecution"/> with raw SQL
/// (<c>INSERT ... ON CONFLICT DO NOTHING</c>), never as tracked entities: the type exists so the table is
/// part of the model and of the migrations history. Not called "inbox": <c>InboxMessage</c> is an
/// Ingestion aggregate.
/// </remarks>
public sealed class ProcessedIntegrationEvent
{
    /// <param name="consumerName">The handler's stable consumer name, e.g. <c>reconciliation.import-charge</c>.</param>
    /// <param name="eventId">The processed event's id.</param>
    /// <param name="processedAt">When the consumer's transaction recorded the event.</param>
    public ProcessedIntegrationEvent(string consumerName, Guid eventId, DateTimeOffset processedAt)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(consumerName);

        ConsumerName = consumerName;
        EventId = eventId;
        ProcessedAt = processedAt;
    }

    public string ConsumerName { get; private set; }

    public Guid EventId { get; private set; }

    public DateTimeOffset ProcessedAt { get; private set; }
}
