namespace Cotejo.Application.Abstractions.Messaging;

/// <summary>
/// Moves pending outbox rows to the consumer handlers (ADR-0008 section 3): claims one batch, delivers
/// each message through the <see cref="IIntegrationEventDispatcher"/> and marks the delivered ones as
/// processed. In v1 PostgreSQL is the queue (<c>PostgresOutboxRelay</c> in <c>Cotejo.Data.Messaging</c>);
/// a broker relay can replace it later behind this port.
/// </summary>
/// <remarks>
/// Delivery is at least once: a message whose handlers did not all succeed stays pending and is claimed
/// again by a later call. Several relays may run at the same time; they never claim the same message
/// at the same time.
/// </remarks>
public interface IOutboxRelay
{
    /// <summary>Claims and dispatches one batch of pending, due outbox messages.</summary>
    /// <param name="cancellationToken">
    /// Cancelling stops the batch: messages not yet marked processed in it stay pending and are
    /// delivered again later.
    /// </param>
    /// <returns>
    /// The number of messages claimed in this batch, processed or not; <c>0</c> when nothing was due or
    /// every due message was claimed by another relay.
    /// </returns>
    Task<int> ProcessBatchAsync(CancellationToken cancellationToken);
}
