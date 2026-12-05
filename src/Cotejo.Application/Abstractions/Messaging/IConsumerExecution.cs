using Cotejo.Domain.Results;

namespace Cotejo.Application.Abstractions.Messaging;

/// <summary>
/// Consumer idempotency guard (ADR-0008 sections 1 and 4, task #32): runs one delivery of an integration
/// event to one consumer at most once, keyed by the consumer's stable name and the event id. The
/// <see cref="IntegrationEventDispatcher"/> calls it for every handler, in the handler's own DI scope.
/// Implemented in <c>Cotejo.Data.Messaging</c> on the scoped <c>CotejoDbContext</c>.
/// </summary>
/// <remarks>
/// <para>
/// The guard wraps the handler in a transaction on the scope's <c>CotejoDbContext</c> and records the
/// key <c>(consumer name, event id)</c> in the same transaction, so the handler's database changes and
/// the key commit together or not at all. A key that is already recorded (or being recorded by a
/// concurrent delivery that then commits) skips the handler.
/// </para>
/// <para>
/// <b>The guard covers only side effects written through <c>CotejoDbContext</c></b> in the handler's
/// scope (tracked changes, <c>ExecuteSql</c>, <c>ExecuteUpdate</c>/<c>ExecuteDelete</c>, outbox rows).
/// Side effects outside it (HTTP calls, files, cache, messages to a broker, another connection) are not
/// rolled back with a failed delivery and can run again on a redelivery: such handlers must be
/// idempotent on their own (e.g. with idempotency keys).
/// </para>
/// </remarks>
public interface IConsumerExecution
{
    /// <summary>
    /// Runs <paramref name="handle"/> unless <paramref name="consumerName"/> already processed
    /// <paramref name="eventId"/>, inside a transaction that also records the key.
    /// </summary>
    /// <param name="consumerName">
    /// The handler's stable <see cref="IIntegrationEventHandler{TEvent}.ConsumerName"/>, never a CLR type name.
    /// </param>
    /// <param name="eventId">The delivered event's <see cref="IIntegrationEvent.EventId"/>.</param>
    /// <param name="handle">
    /// The handler body. It must not begin or commit a transaction of its own; it may call
    /// <c>SaveChanges</c>, and pending tracked changes are saved by the guard when it succeeds.
    /// </param>
    /// <param name="cancellationToken">Passed to <paramref name="handle"/> and to the database calls.</param>
    /// <returns>
    /// Success when the handler ran and committed, or was skipped because the key is already recorded.
    /// The handler's failed <see cref="Result"/> when it failed: the transaction is rolled back, so no key
    /// is recorded and the event is processed again on redelivery.
    /// </returns>
    /// <exception cref="ArgumentException"><paramref name="consumerName"/> is null, empty or white space.</exception>
    /// <exception cref="ArgumentNullException"><paramref name="handle"/> is <see langword="null"/>.</exception>
    /// <remarks>
    /// An exception thrown by <paramref name="handle"/> rolls the transaction back and propagates.
    /// </remarks>
    Task<Result> RunOnceAsync(
        string consumerName,
        Guid eventId,
        Func<CancellationToken, ValueTask<Result>> handle,
        CancellationToken cancellationToken);
}
