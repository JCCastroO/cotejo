using Cotejo.Application.Abstractions.Messaging;

// Test-only integration events. They live in the test assembly but in the ADR-0006 namespaces
// Cotejo.Application.<Module>.IntegrationEvents, because the registry derives the owning module from
// the event's namespace. The architecture tests scan only the production assemblies, so these types
// never count as real module contracts.
namespace Cotejo.Application.Ledger.IntegrationEvents
{
    public sealed record TestChargeRecorded(
        Guid EventId,
        DateTimeOffset OccurredAt,
        Guid TenantId,
        string ChargeId,
        decimal Amount) : IIntegrationEvent;

    public sealed record TestChargeCancelled(
        Guid EventId,
        DateTimeOffset OccurredAt,
        Guid TenantId,
        string ChargeId) : IIntegrationEvent;
}

namespace Cotejo.Application.Reconciliation.IntegrationEvents
{
    public sealed record TestRunCompleted(
        Guid EventId,
        DateTimeOffset OccurredAt,
        Guid TenantId) : IIntegrationEvent;
}

namespace Cotejo.Application.UnitTests.Abstractions.Messaging.Fixtures
{
    /// <summary>An event outside any <c>Cotejo.Application.&lt;Module&gt;.IntegrationEvents</c> namespace.</summary>
    public sealed record TestEventWithoutModule(
        Guid EventId,
        DateTimeOffset OccurredAt,
        Guid TenantId) : IIntegrationEvent;
}
