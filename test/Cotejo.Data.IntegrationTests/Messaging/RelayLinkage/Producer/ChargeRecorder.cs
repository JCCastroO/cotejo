using Cotejo.Application.Abstractions.Messaging;
using Cotejo.Application.Ledger.IntegrationEvents;
using Cotejo.Domain.Abstractions;

namespace Cotejo.Data.IntegrationTests.Messaging.RelayLinkage.Producer;

/// <summary>
/// Test producer, standing in for a Ledger command handler: records a charge and publishes
/// <see cref="RelayTestChargeRecorded"/> through the outbox. It knows nothing about any consumer.
/// </summary>
public sealed class ChargeRecorder(IOutbox outbox, CotejoDbContext dbContext)
{
    public async Task<RelayTestChargeRecorded> RecordAsync(Guid tenantId, string chargeId, decimal amount, CancellationToken cancellationToken)
    {
        var evt = new RelayTestChargeRecorded(EntityId.New(), DateTimeOffset.UtcNow, tenantId, chargeId, amount);
        outbox.Enqueue(evt, "Charge", EntityId.New());
        await dbContext.SaveChangesAsync(cancellationToken);
        return evt;
    }
}
