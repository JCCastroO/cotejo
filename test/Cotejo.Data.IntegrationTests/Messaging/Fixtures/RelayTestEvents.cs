using Cotejo.Application.Abstractions.Messaging;

// Test-only integration event of the relay tests. It lives in the test assembly but in the ADR-0006
// namespace Cotejo.Application.<Module>.IntegrationEvents, because the registry derives the owning
// module from the event's namespace.
namespace Cotejo.Application.Ledger.IntegrationEvents
{
    public sealed record RelayTestChargeRecorded(
        Guid EventId,
        DateTimeOffset OccurredAt,
        Guid TenantId,
        string ChargeId,
        decimal Amount) : IIntegrationEvent;
}

namespace Cotejo.Data.IntegrationTests.Messaging.Fixtures
{
    using Cotejo.Application.Ledger.IntegrationEvents;
    using Cotejo.Domain.Abstractions;

    public static class RelayTestEvents
    {
        public const string ChargeRecordedName = "ledger.relay-test-charge-recorded.v1";

        public static RelayTestChargeRecorded NewChargeRecorded(string chargeId = "ch_42", decimal amount = 1234.56m) =>
            new(
                EventId: EntityId.New(),
                OccurredAt: new DateTimeOffset(2026, 12, 5, 7, 30, 0, TimeSpan.Zero),
                TenantId: EntityId.New(),
                ChargeId: chargeId,
                Amount: amount);
    }
}
