using Cotejo.Domain.Results;

namespace Cotejo.Application.Abstractions.Messaging;

/// <summary>
/// Handles an integration event of another module (ADR-0008 section 2). Lives in the consumer module
/// <c>Cotejo.Application.&lt;Consumer&gt;</c> and handles only events of producers allowed by the
/// ADR-0006 matrix. This is not a Mediator handler: the dispatcher runs each handler in its own DI
/// scope and transaction.
/// </summary>
/// <remarks>
/// <para>
/// Handlers must be idempotent. Delivery is at least once and in no particular order: the same
/// event may arrive more than once (after a failure, a relay crash or a retry) and after later
/// events. The dispatcher's idempotency guard (<see cref="IConsumerExecution"/>), keyed by
/// <see cref="ConsumerName"/> and <see cref="IIntegrationEvent.EventId"/>, covers only side effects
/// written through the scoped <c>CotejoDbContext</c>; effects outside it (HTTP calls, files, cache)
/// must be idempotent by themselves.
/// </para>
/// <para>
/// Return a failed <see cref="Result"/> (for instance one received from a command of the module) to
/// fail the delivery: the handler's transaction rolls back and the event is delivered again.
/// </para>
/// </remarks>
/// <typeparam name="TEvent">The integration event handled.</typeparam>
public interface IIntegrationEventHandler<in TEvent>
    where TEvent : IIntegrationEvent
{
    /// <summary>
    /// The stable consumer name, <c>&lt;consumer-module&gt;.&lt;handler-kebab&gt;</c>, e.g.
    /// <c>reconciliation.import-charge</c>. Declare it as a constant: it must never be derived from
    /// the CLR type name, because the idempotency guard persists it. Renaming or moving the class must
    /// keep the consumer name; changing the consumer name makes every past event look new to this
    /// handler.
    /// </summary>
    string ConsumerName { get; }

    /// <summary>Handles one delivery of <paramref name="integrationEvent"/>.</summary>
    /// <returns>A success, or a failure that makes the event be delivered again.</returns>
    ValueTask<Result> HandleAsync(TEvent integrationEvent, CancellationToken cancellationToken);
}
