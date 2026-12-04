namespace Cotejo.Domain.Abstractions;

/// <summary>
/// Something that happened inside an aggregate, raised through <see cref="AggregateRoot.Raise"/>.
/// Our own marker type, never a Mediator type (ADR-0001); Application adapts it to Mediator
/// notifications for in-module handlers (ADR-0006 section 5).
/// </summary>
public interface IDomainEvent;
