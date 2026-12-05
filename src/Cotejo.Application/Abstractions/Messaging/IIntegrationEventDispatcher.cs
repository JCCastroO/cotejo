namespace Cotejo.Application.Abstractions.Messaging;

/// <summary>
/// Delivers one integration event to every in-process consumer handler (ADR-0008 section 2). Called
/// by the outbox relay after it has deserialized a claimed row through the
/// <see cref="IntegrationEventRegistry"/>.
/// </summary>
public interface IIntegrationEventDispatcher
{
    /// <summary>
    /// Runs every <see cref="IIntegrationEventHandler{TEvent}"/> registered with
    /// <c>AddIntegrationEventHandler</c> for the runtime type of
    /// <paramref name="integrationEvent"/>, sequentially, each in its own DI scope and through that
    /// scope's <see cref="IConsumerExecution"/> guard, so a consumer that already processed the event
    /// is skipped.
    /// </summary>
    /// <param name="integrationEvent">The event; its runtime type selects the handlers.</param>
    /// <param name="cancellationToken">Passed to every handler. Cancelling it stops the dispatch.</param>
    /// <returns>
    /// One result per handler, in registration order; empty when no handler is registered. A handler
    /// that throws, returns a failed result or cannot be resolved is a failed result, never an exception,
    /// and does not stop the other handlers.
    /// </returns>
    /// <exception cref="ArgumentNullException"><paramref name="integrationEvent"/> is <see langword="null"/>.</exception>
    /// <exception cref="OperationCanceledException">
    /// <paramref name="cancellationToken"/> was cancelled. Cancellation is the caller's decision (e.g. host
    /// shutdown), not a handler failure, so it propagates and the remaining handlers do not run; the
    /// relay does not mark the event processed and it is delivered again later.
    /// </exception>
    Task<IReadOnlyList<IntegrationEventHandlerResult>> DispatchAsync(
        IIntegrationEvent integrationEvent,
        CancellationToken cancellationToken);
}
