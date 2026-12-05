using Cotejo.Application.Abstractions.Messaging;
using Cotejo.Domain.Results;

// The fixture namespaces play the Application layer of Ledger, Reconciliation and Closing, with the
// real ADR-0006 matrix rows (Reconciliation <- Ledger and Closing <- Ledger allowed, Ledger <- anything
// forbidden).
namespace Cotejo.ArchitectureTests.Fixtures.IntegrationEventHandlers.Ledger.IntegrationEvents
{
    /// <summary>Stands in for a Ledger integration event.</summary>
    internal sealed record ChargeRecorded(Guid EventId, DateTimeOffset OccurredAt, Guid TenantId) : IIntegrationEvent;
}

namespace Cotejo.ArchitectureTests.Fixtures.IntegrationEventHandlers.Reconciliation.IntegrationEvents
{
    /// <summary>Stands in for a Reconciliation integration event.</summary>
    internal sealed record MatchLinkCreated(Guid EventId, DateTimeOffset OccurredAt, Guid TenantId) : IIntegrationEvent;
}

namespace Cotejo.ArchitectureTests.Fixtures.IntegrationEventHandlers.Shared
{
    /// <summary>Stands in for an integration event that belongs to no module.</summary>
    internal sealed record UnownedEvent(Guid EventId, DateTimeOffset OccurredAt, Guid TenantId) : IIntegrationEvent;

    /// <summary>Forbidden: a handler outside every module.</summary>
    internal sealed class OrphanChargeHandler : FixtureHandler<Ledger.IntegrationEvents.ChargeRecorded>;

    /// <summary>Base of the fixture handlers: a constant consumer name and a no-op handle.</summary>
    internal abstract class FixtureHandler<TEvent> : IIntegrationEventHandler<TEvent>
        where TEvent : IIntegrationEvent
    {
        public string ConsumerName => "fixture.handler";

        public ValueTask<Result> HandleAsync(TEvent integrationEvent, CancellationToken cancellationToken) =>
            ValueTask.FromResult(Result.Success());
    }
}

namespace Cotejo.ArchitectureTests.Fixtures.IntegrationEventHandlers.Reconciliation
{
    using Cotejo.ArchitectureTests.Fixtures.IntegrationEventHandlers.Ledger.IntegrationEvents;
    using Cotejo.ArchitectureTests.Fixtures.IntegrationEventHandlers.Shared;

    /// <summary>Allowed: Reconciliation handles a Ledger event (Reconciliation &lt;- Ledger is in the matrix).</summary>
    internal sealed class ImportChargeHandler : FixtureHandler<ChargeRecorded>;
}

namespace Cotejo.ArchitectureTests.Fixtures.IntegrationEventHandlers.Ledger
{
    using Cotejo.ArchitectureTests.Fixtures.IntegrationEventHandlers.Ledger.IntegrationEvents;
    using Cotejo.ArchitectureTests.Fixtures.IntegrationEventHandlers.Reconciliation.IntegrationEvents;
    using Cotejo.ArchitectureTests.Fixtures.IntegrationEventHandlers.Shared;

    /// <summary>Forbidden: Ledger &lt;- Reconciliation is not in the matrix.</summary>
    internal sealed class LedgerHandlerOfMatchLink : FixtureHandler<MatchLinkCreated>;

    /// <summary>Forbidden: a module never handles its own integration events.</summary>
    internal sealed class LedgerHandlerOfOwnEvent : FixtureHandler<ChargeRecorded>;
}

namespace Cotejo.ArchitectureTests.Fixtures.IntegrationEventHandlers.Closing
{
    using Cotejo.ArchitectureTests.Fixtures.IntegrationEventHandlers.Shared;

    /// <summary>Forbidden: handles an event that is no module's integration event.</summary>
    internal sealed class ClosingHandlerOfUnownedEvent : FixtureHandler<UnownedEvent>;
}

namespace Cotejo.ArchitectureTests.Fixtures.IntegrationEventHandlers.Closing.IntegrationEvents
{
    using Cotejo.ArchitectureTests.Fixtures.IntegrationEventHandlers.Ledger.IntegrationEvents;
    using Cotejo.ArchitectureTests.Fixtures.IntegrationEventHandlers.Shared;

    /// <summary>
    /// Forbidden: Closing &lt;- Ledger is in the matrix, but a handler lives in the consumer module,
    /// not in its <c>IntegrationEvents</c> namespace (the public surface).
    /// </summary>
    internal sealed class HandlerInPublicSurface : FixtureHandler<ChargeRecorded>;
}
