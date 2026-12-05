using Cotejo.Application.Abstractions.Messaging;
using Cotejo.Application.Ledger.IntegrationEvents;
using Cotejo.Domain.Results;
using Microsoft.EntityFrameworkCore;

namespace Cotejo.Data.IntegrationTests.Messaging.RelayLinkage.Consumer;

/// <summary>
/// Test consumer, standing in for a Reconciliation handler: imports the charge published by Ledger into
/// its own table, through its own scoped <see cref="CotejoDbContext"/>. It depends on the event contract
/// only, never on the producer.
/// </summary>
public sealed class ChargeImportHandler(CotejoDbContext dbContext) : IIntegrationEventHandler<RelayTestChargeRecorded>
{
    public const string Name = "reconciliation.relay-test-import-charge";

    public const string CreateTableSql =
        "CREATE SCHEMA relay_consumer; CREATE TABLE relay_consumer.imported_charges "
        + "(event_id uuid PRIMARY KEY, tenant_id uuid NOT NULL, charge_id text NOT NULL, amount numeric NOT NULL);";

    public string ConsumerName => Name;

    public async ValueTask<Result> HandleAsync(RelayTestChargeRecorded integrationEvent, CancellationToken cancellationToken)
    {
        await dbContext.Database.ExecuteSqlAsync(
            $"""
            INSERT INTO relay_consumer.imported_charges (event_id, tenant_id, charge_id, amount)
            VALUES ({integrationEvent.EventId}, {integrationEvent.TenantId}, {integrationEvent.ChargeId}, {integrationEvent.Amount})
            """,
            cancellationToken);
        return Result.Success();
    }
}
