using Mediator;

namespace Cotejo.ArchitectureTests.Fixtures.ForeignMediatorTraffic.Ledger
{
    /// <summary>Stands in for a Mediator command of the Ledger module.</summary>
    internal sealed record RecordCharge(Guid ChargeId) : ICommand;

    /// <summary>Stands in for the Ledger handler of <see cref="RecordCharge"/>.</summary>
    internal sealed class RecordChargeHandler : ICommandHandler<RecordCharge>
    {
        public ValueTask<Unit> Handle(RecordCharge command, CancellationToken cancellationToken) =>
            ValueTask.FromResult(Unit.Value);
    }

    /// <summary>Allowed: a Ledger type sending a Ledger command.</summary>
    internal sealed class LedgerSendingOwnCommand(ISender sender)
    {
        public ValueTask<Unit> Run(CancellationToken cancellationToken) =>
            sender.Send(new RecordCharge(Guid.Empty), cancellationToken);
    }
}

namespace Cotejo.ArchitectureTests.Fixtures.ForeignMediatorTraffic.Ledger.IntegrationEvents
{
    /// <summary>
    /// Stands in for a Mediator query that Ledger put in its <c>IntegrationEvents</c> namespace. The
    /// namespace rule would let a matrix consumer reference it; the Mediator rule still forbids it,
    /// because requests never cross modules (ADR-0006 section 5).
    /// </summary>
    internal sealed record GetChargeAmount(Guid ChargeId) : IQuery<decimal>;
}

namespace Cotejo.ArchitectureTests.Fixtures.ForeignMediatorTraffic.Reconciliation
{
    using Cotejo.ArchitectureTests.Fixtures.ForeignMediatorTraffic.Ledger;
    using Cotejo.ArchitectureTests.Fixtures.ForeignMediatorTraffic.Ledger.IntegrationEvents;

    /// <summary>
    /// Forbidden: a Reconciliation type sending a Ledger query through <see cref="ISender"/>; the
    /// request type appears only inside a method body.
    /// </summary>
    internal sealed class ReconciliationSendingLedgerQuery(ISender sender)
    {
        public ValueTask<decimal> Run(CancellationToken cancellationToken) =>
            sender.Send(new GetChargeAmount(Guid.Empty), cancellationToken);
    }

    /// <summary>Forbidden: a Reconciliation type calling a Ledger handler directly.</summary>
    internal sealed class ReconciliationCallingLedgerHandler(RecordChargeHandler handler)
    {
        public ValueTask<Unit> Run(CancellationToken cancellationToken) =>
            handler.Handle(new RecordCharge(Guid.Empty), cancellationToken);
    }
}
