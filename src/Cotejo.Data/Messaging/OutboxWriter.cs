using System.Diagnostics;
using Cotejo.Application.Abstractions.Messaging;
using Cotejo.Domain.Abstractions;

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
    /// <exception cref="InvalidOperationException">The event type is not registered in the registry.</exception>
    public void Enqueue(IIntegrationEvent evt, string aggregateType, Guid aggregateId)
    {
        ArgumentNullException.ThrowIfNull(evt);
        ArgumentException.ThrowIfNullOrWhiteSpace(aggregateType);

        var serialized = registry.Serialize(evt);
        var now = timeProvider.GetUtcNow();

        dbContext.Set<OutboxMessage>().Add(new OutboxMessage(
            EntityId.New(now),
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
