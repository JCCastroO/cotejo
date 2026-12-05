using Cotejo.Application.Abstractions.Messaging;
using Cotejo.Domain.Abstractions;

// The fixture namespaces play a Domain and an Application layer: Domain types in
// ...IntegrationEventContracts.Domain.<Module>, integration events in
// ...IntegrationEventContracts.Application.<Module>.IntegrationEvents.
namespace Cotejo.ArchitectureTests.Fixtures.IntegrationEventContracts.Domain.Ledger
{
    /// <summary>Stands in for a Ledger aggregate.</summary>
    internal sealed class Charge(Guid id) : AggregateRoot(id);

    /// <summary>Stands in for a Ledger Domain enum.</summary>
    internal enum ChargeStatus
    {
        Pending,
        Settled,
    }
}

namespace Cotejo.ArchitectureTests.Fixtures.IntegrationEventContracts.Application.Ledger.IntegrationEvents
{
    /// <summary>A contract enum, declared next to the events.</summary>
    internal enum ChargeChannel
    {
        Card,
        Pix,
    }

    /// <summary>A contract type carried by an event.</summary>
    internal sealed record ChargeLine(int Installment, decimal Amount);

    /// <summary>Allowed: a sealed record with primitive, Guid, DateTimeOffset, enum and contract members.</summary>
    internal sealed record ChargeRecorded(
        Guid EventId,
        DateTimeOffset OccurredAt,
        Guid TenantId,
        string ChargeId,
        decimal Amount,
        long? AcquirerReference,
        ChargeChannel Channel,
        DayOfWeek SettlementDay,
        ChargeLine FirstLine,
        IReadOnlyList<ChargeLine> Lines,
        ChargeLine[] Refunds) : IIntegrationEvent;
}

namespace Cotejo.ArchitectureTests.Fixtures.IntegrationEventContracts.Application.Reconciliation.IntegrationEvents
{
    using Cotejo.ArchitectureTests.Fixtures.IntegrationEventContracts.Domain.Ledger;

    /// <summary>Forbidden: exposes a Domain aggregate and a Domain enum.</summary>
    internal sealed record ChargeMatched(
        Guid EventId,
        DateTimeOffset OccurredAt,
        Guid TenantId,
        Charge Charge,
        ChargeStatus Status) : IIntegrationEvent;

    /// <summary>A contract type that wraps a Domain aggregate.</summary>
    internal sealed record MatchSnapshot(Guid MatchId, Charge Charge);

    /// <summary>Forbidden: exposes a Domain aggregate through a contract type.</summary>
    internal sealed record MatchSnapshotTaken(
        Guid EventId,
        DateTimeOffset OccurredAt,
        Guid TenantId,
        MatchSnapshot Snapshot) : IIntegrationEvent;

    /// <summary>Forbidden: a record, but not sealed.</summary>
    internal record MatchRunStarted(Guid EventId, DateTimeOffset OccurredAt, Guid TenantId) : IIntegrationEvent;

    /// <summary>Forbidden: sealed, but a class, not a record.</summary>
    internal sealed class MatchRunFinished : IIntegrationEvent
    {
        public Guid EventId { get; init; }

        public DateTimeOffset OccurredAt { get; init; }

        public Guid TenantId { get; init; }
    }
}

namespace Cotejo.ArchitectureTests.Fixtures.IntegrationEventContracts.Application.Reconciliation
{
    /// <summary>Forbidden: an integration event outside the module's <c>IntegrationEvents</c> namespace.</summary>
    internal sealed record DivergenceOpened(Guid EventId, DateTimeOffset OccurredAt, Guid TenantId) : IIntegrationEvent;
}
