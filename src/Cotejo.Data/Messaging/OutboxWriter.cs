using System.Diagnostics;
using Cotejo.Application.Abstractions.Messaging;

namespace Cotejo.Data.Messaging;

/// <summary>
/// The <see cref="IOutbox"/> implementation (ADR-0008 section 1, task #29): adds an
/// <see cref="OutboxMessage"/> to the scoped <see cref="CotejoDbContext"/>, so the row is written by
/// the same <c>SaveChanges</c>, in the same transaction, as the business change of that scope.
/// Registered scoped by <see cref="DependencyInjection.AddData"/>.
/// </summary>
/// <remarks>
/// <para>
/// Calls <c>Add</c> only: it never saves, opens a connection or begins a transaction. Atomicity comes
/// from sharing the scoped context; a caller that needs an explicit transaction runs it inside
/// <c>Database.CreateExecutionStrategy()</c> (ADR-0005).
/// </para>
/// <para>
/// The row id is the event's <see cref="IIntegrationEvent.EventId"/>: the outbox id is also the message id
/// (ADR-0008 sections 4 and 6), so the same event enqueued twice fails instead of producing two
/// messages (a tracking conflict at <c>Add</c> in one unit of work, a primary-key violation at
/// <c>SaveChanges</c> otherwise).
/// </para>
/// <para>
/// Besides the scoped context it uses two stateless singletons: the <see cref="IntegrationEventRegistry"/>
/// for the stable name and the payload, and the <see cref="TimeProvider"/> for the timestamps.
/// </para>
/// </remarks>
public sealed class OutboxWriter(CotejoDbContext dbContext, IntegrationEventRegistry registry, TimeProvider timeProvider)
    : IOutbox
{
    /// <inheritdoc />
    /// <exception cref="ArgumentNullException"><paramref name="evt"/> or <paramref name="aggregateType"/> is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentException"><paramref name="aggregateType"/> is empty or white space.</exception>
    /// <exception cref="InvalidOperationException">
    /// The event type is not registered in the registry, or an event with the same
    /// <see cref="IIntegrationEvent.EventId"/> is already enqueued in this unit of work.
    /// </exception>
    public void Enqueue(IIntegrationEvent evt, string aggregateType, Guid aggregateId)
    {
        ArgumentNullException.ThrowIfNull(evt);
        ArgumentException.ThrowIfNullOrWhiteSpace(aggregateType);

        var messages = dbContext.Set<OutboxMessage>();

        // Checked before Add: a failed Add leaves a detached entry that breaks the next SaveChanges,
        // which would also lose the business change of this unit of work.
        if (messages.Local.FindEntry(evt.EventId) is not null)
        {
            throw new InvalidOperationException(
                $"Integration event {evt.EventId} is already enqueued in this unit of work; "
                + "an event is written to the outbox once.");
        }

        var serialized = registry.Serialize(evt);
        var now = timeProvider.GetUtcNow();

        messages.Add(new OutboxMessage(
            evt.EventId,
            evt.TenantId,
            aggregateType,
            aggregateId,
            serialized.Type,
            serialized.Payload,
            CurrentTraceParent(),
            createdAt: now,
            nextAttemptAt: now));
    }

    // Only a W3C id is a valid traceparent; a hierarchical id cannot continue the trace in the relay.
    private static string? CurrentTraceParent() =>
        Activity.Current is { IdFormat: ActivityIdFormat.W3C } activity ? activity.Id : null;
}
