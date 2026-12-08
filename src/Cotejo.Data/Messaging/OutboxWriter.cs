using System.Diagnostics;
using Cotejo.Application.Abstractions.Messaging;
using Cotejo.Application.Abstractions.MultiTenancy;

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
/// <para>
/// Tenant rule (ADR-0012 section 2, task #124): the event stays the source of <c>tenant_id</c>, and the writer
/// checks it against the scope's <see cref="ITenantContext"/>. When a tenant is resolved, a different
/// <see cref="IIntegrationEvent.TenantId"/> throws. When none is, only a <see cref="ActorKind.Platform"/> actor
/// may enqueue (a platform action concerns a tenant it does not belong to). Exception messages never carry a
/// tenant id.
/// </para>
/// </remarks>
public sealed class OutboxWriter(
    CotejoDbContext dbContext,
    IntegrationEventRegistry registry,
    TimeProvider timeProvider,
    ITenantContext tenantContext,
    ICurrentActor currentActor)
    : IOutbox
{
    /// <inheritdoc />
    /// <exception cref="ArgumentNullException"><paramref name="evt"/> or <paramref name="aggregateType"/> is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentException"><paramref name="aggregateType"/> is empty or white space.</exception>
    /// <exception cref="InvalidOperationException">
    /// The event type is not registered in the registry, or an event with the same
    /// <see cref="IIntegrationEvent.EventId"/> is already enqueued in this unit of work, the event's tenant differs
    /// from the scope's tenant, or the scope has no tenant and its actor is not a platform actor.
    /// </exception>
    public void Enqueue(IIntegrationEvent evt, string aggregateType, Guid aggregateId)
    {
        ArgumentNullException.ThrowIfNull(evt);
        ArgumentException.ThrowIfNullOrWhiteSpace(aggregateType);
        EnsureTenantAllowed(evt);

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

    private void EnsureTenantAllowed(IIntegrationEvent evt)
    {
        if (tenantContext.TryGetTenantId(out var tenantId))
        {
            if (evt.TenantId != tenantId)
            {
                throw new InvalidOperationException(
                    "The integration event belongs to a different tenant than the current scope; "
                    + "an event is enqueued for the tenant being served.");
            }

            return;
        }

        if (!IsPlatformActor())
        {
            throw new InvalidOperationException(
                "No tenant was resolved for this scope; only a platform actor may enqueue an integration event without one.");
        }
    }

    // ICurrentActor throws when the scope has no actor; that is "not a platform actor".
    private bool IsPlatformActor()
    {
        try
        {
            return currentActor.Kind == ActorKind.Platform;
        }
        catch (InvalidOperationException)
        {
            return false;
        }
    }

    // Only a W3C id is a valid traceparent; a hierarchical id cannot continue the trace in the relay.
    private static string? CurrentTraceParent() =>
        Activity.Current is { IdFormat: ActivityIdFormat.W3C } activity ? activity.Id : null;
}
