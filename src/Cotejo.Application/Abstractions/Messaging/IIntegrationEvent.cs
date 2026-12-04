namespace Cotejo.Application.Abstractions.Messaging;

/// <summary>
/// Implemented by every integration event: an immutable, serializable record in
/// <c>Cotejo.Application.&lt;Module&gt;.IntegrationEvents</c>, the only public surface of a module
/// (ADR-0006 section 3, ADR-0008). Modules talk to each other only through these events, written to
/// the outbox (<see cref="IOutbox"/>) and delivered at least once.
/// </summary>
/// <remarks>
/// Every event type is registered under a stable name in the <see cref="IntegrationEventRegistry"/>;
/// the name, never the CLR type name, identifies the event on the wire. Integration events implement
/// no Mediator type (ADR-0008 section 2).
/// </remarks>
public interface IIntegrationEvent
{
    /// <summary>Unique id of this event occurrence (UUID v7). Consumers use it to detect duplicates.</summary>
    Guid EventId { get; }

    /// <summary>When the business fact happened. Serialized in UTC (offset <c>+00:00</c>).</summary>
    DateTimeOffset OccurredAt { get; }

    /// <summary>The tenant the business fact belongs to.</summary>
    Guid TenantId { get; }
}
