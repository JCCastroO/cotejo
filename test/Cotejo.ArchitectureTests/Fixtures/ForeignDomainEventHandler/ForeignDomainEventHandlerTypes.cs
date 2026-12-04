using Cotejo.Domain.Abstractions;
using Mediator;

namespace Cotejo.ArchitectureTests.Fixtures.ForeignDomainEventHandler
{
    /// <summary>Stands in for the Application adapter of a domain event to a Mediator notification.</summary>
    internal sealed record DomainEventNotification<TEvent>(TEvent DomainEvent) : INotification
        where TEvent : IDomainEvent;
}

namespace Cotejo.ArchitectureTests.Fixtures.ForeignDomainEventHandler.Ledger
{
    /// <summary>Stands in for a domain event raised by a Ledger aggregate.</summary>
    internal sealed record ChargeImported(Guid ChargeId) : IDomainEvent;

    /// <summary>Allowed: a Ledger handler of a Ledger domain event.</summary>
    internal sealed class ChargeImportedHandler : INotificationHandler<DomainEventNotification<ChargeImported>>
    {
        public ValueTask Handle(
            DomainEventNotification<ChargeImported> notification,
            CancellationToken cancellationToken) => ValueTask.CompletedTask;
    }
}

namespace Cotejo.ArchitectureTests.Fixtures.ForeignDomainEventHandler.Reconciliation
{
    using Cotejo.ArchitectureTests.Fixtures.ForeignDomainEventHandler.Ledger;

    /// <summary>
    /// Forbidden: a Reconciliation handler of a notification wrapping a Ledger domain event
    /// (ADR-0006 section 5). Across modules only integration events may travel.
    /// </summary>
    internal sealed class ReconciliationHandlerOfLedgerEvent : INotificationHandler<DomainEventNotification<ChargeImported>>
    {
        public ValueTask Handle(
            DomainEventNotification<ChargeImported> notification,
            CancellationToken cancellationToken) => ValueTask.CompletedTask;
    }
}
