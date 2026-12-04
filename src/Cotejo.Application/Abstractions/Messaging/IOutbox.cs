namespace Cotejo.Application.Abstractions.Messaging;

/// <summary>
/// Outbox port (ADR-0008 section 1): adds an integration event to the current unit of work, so it is
/// written by the same <c>SaveChanges</c>, in the same transaction, as the business change.
/// Implemented in <c>Cotejo.Data.Messaging</c>.
/// </summary>
/// <remarks>
/// Enqueue only: the port never saves, commits, sends, publishes or flushes. The relay delivers the
/// events after the transaction commits.
/// </remarks>
public interface IOutbox
{
    /// <summary>
    /// Adds <paramref name="evt"/> to the current unit of work. Does not open a connection or call
    /// <c>SaveChanges</c>.
    /// </summary>
    /// <param name="evt">The integration event; its type must be registered in the <see cref="IntegrationEventRegistry"/>.</param>
    /// <param name="aggregateType">The type of the aggregate whose change produced the event, e.g. <c>Charge</c>.</param>
    /// <param name="aggregateId">The id of that aggregate.</param>
    void Enqueue(IIntegrationEvent evt, string aggregateType, Guid aggregateId);
}
