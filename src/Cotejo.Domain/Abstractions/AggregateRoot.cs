using System.Collections.ObjectModel;

namespace Cotejo.Domain.Abstractions;

/// <summary>
/// Base of every aggregate root: identified by a <see cref="Guid"/> (UUID v7, see
/// <see cref="EntityId"/>) and collecting the domain events it raises until they are dispatched.
/// </summary>
public abstract class AggregateRoot
{
    private readonly List<IDomainEvent> _domainEvents = [];
    private readonly ReadOnlyCollection<IDomainEvent> _domainEventsView;

    /// <summary>Creates the aggregate with an existing id (new ids come from <see cref="EntityId.New()"/>).</summary>
    /// <exception cref="ArgumentException"><paramref name="id"/> is <see cref="Guid.Empty"/>.</exception>
    protected AggregateRoot(Guid id)
    {
        if (id == Guid.Empty)
        {
            throw new ArgumentException("An aggregate id cannot be empty.", nameof(id));
        }

        Id = id;
        _domainEventsView = _domainEvents.AsReadOnly();
    }

    /// <summary>The aggregate's identity.</summary>
    public Guid Id { get; }

    /// <summary>
    /// The events raised since the last <see cref="ClearDomainEvents"/>, in raise order. A read-only
    /// view: it cannot be cast back to a mutable list, and every mutating member throws
    /// <see cref="NotSupportedException"/>.
    /// </summary>
    public IReadOnlyCollection<IDomainEvent> DomainEvents => _domainEventsView;

    /// <summary>Removes every raised event, once they have been dispatched.</summary>
    public void ClearDomainEvents() => _domainEvents.Clear();

    /// <summary>Records <paramref name="domainEvent"/> as raised by this aggregate.</summary>
    /// <exception cref="ArgumentNullException"><paramref name="domainEvent"/> is <see langword="null"/>.</exception>
    protected void Raise(IDomainEvent domainEvent)
    {
        ArgumentNullException.ThrowIfNull(domainEvent);
        _domainEvents.Add(domainEvent);
    }
}
