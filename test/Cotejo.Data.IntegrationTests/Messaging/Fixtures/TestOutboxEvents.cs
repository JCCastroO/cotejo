using Cotejo.Application.Abstractions.Messaging;

// Test-only integration event. It lives in the test assembly but in the ADR-0006 namespace
// Cotejo.Application.<Module>.IntegrationEvents, because the registry derives the owning module from
// the event's namespace. The architecture tests scan only the production assemblies.
namespace Cotejo.Application.Ledger.IntegrationEvents
{
    public sealed record OutboxWriterTestChargeRecorded(
        Guid EventId,
        DateTimeOffset OccurredAt,
        Guid TenantId,
        string ChargeId,
        decimal Amount) : IIntegrationEvent;
}

namespace Cotejo.Data.IntegrationTests.Messaging.Fixtures
{
    using Cotejo.Application.Ledger.IntegrationEvents;

    public static class TestOutboxEvents
    {
        public const string ChargeRecordedName = "ledger.outbox-writer-test-charge-recorded.v1";

        public static IntegrationEventRegistry CreateRegistry()
        {
            var registry = new IntegrationEventRegistry();
            registry.Register<OutboxWriterTestChargeRecorded>(ChargeRecordedName);
            return registry;
        }
    }
}
