using Cotejo.Data.IntegrationTests.Infrastructure;
using Cotejo.Data.IntegrationTests.Messaging.Fixtures;
using Cotejo.Data.Messaging;
using Npgsql;

namespace Cotejo.Data.IntegrationTests.Messaging;

/// <summary>
/// Task #32: a migration creates <c>messaging.processed_integration_events</c>, the consumer idempotency
/// table, keyed by <c>(consumer_name, event_id)</c>, with no foreign key to the outbox.
/// </summary>
[Collection(PostgreSqlCollection.Name)]
public sealed class ProcessedIntegrationEventsMigrationTests(PostgreSqlFixture postgres) : IAsyncLifetime
{
    private MigratedDatabase _database = null!;

    public async Task InitializeAsync() => _database = await MigratedDatabase.CreateAsync(postgres.ConnectionString, "processed_events");

    public async Task DisposeAsync() => await _database.DisposeAsync();

    [Fact]
    public async Task Migrate_creates_processed_integration_events_with_the_expected_columns()
    {
        var columns = await _database.QueryAsync(
            """
            SELECT column_name, data_type, is_nullable, column_default
            FROM information_schema.columns
            WHERE table_schema = 'messaging' AND table_name = 'processed_integration_events'
            """,
            reader => (
                Name: reader.GetString(0),
                Type: reader.GetString(1),
                Nullable: reader.GetString(2) == "YES",
                Default: reader.IsDBNull(3) ? null : reader.GetString(3)));

        columns.Should().BeEquivalentTo(
        [
            (Name: "consumer_name", Type: "text", Nullable: false, Default: (string?)null),
            (Name: "event_id", Type: "uuid", Nullable: false, Default: (string?)null),
            (Name: "processed_at", Type: "timestamp with time zone", Nullable: false, Default: (string?)null),
        ]);
        ProcessedIntegrationEventConfiguration.TableName.Should().Be("processed_integration_events");
    }

    [Fact]
    public async Task Migrate_makes_consumer_name_and_event_id_the_primary_key_in_that_order()
    {
        var keyColumns = await _database.QueryAsync(
            """
            SELECT tc.constraint_name, kcu.column_name
            FROM information_schema.table_constraints tc
            JOIN information_schema.key_column_usage kcu
              ON kcu.constraint_schema = tc.constraint_schema AND kcu.constraint_name = tc.constraint_name
            WHERE tc.table_schema = 'messaging' AND tc.table_name = 'processed_integration_events'
              AND tc.constraint_type = 'PRIMARY KEY'
            ORDER BY kcu.ordinal_position
            """,
            reader => (Name: reader.GetString(0), Column: reader.GetString(1)));

        keyColumns.Should().Equal(
            ("pk_processed_integration_events", "consumer_name"),
            ("pk_processed_integration_events", "event_id"));
    }

    [Fact]
    public async Task The_table_has_no_foreign_key_so_outbox_rows_can_be_cleaned_up_independently()
    {
        var foreignKeys = await _database.QueryAsync(
            """
            SELECT constraint_name FROM information_schema.table_constraints
            WHERE table_schema = 'messaging' AND table_name = 'processed_integration_events'
              AND constraint_type = 'FOREIGN KEY'
            """,
            reader => reader.GetString(0));

        foreignKeys.Should().BeEmpty();
    }

    [Fact]
    public async Task A_second_row_for_the_same_consumer_and_event_is_rejected()
    {
        var eventId = Guid.CreateVersion7();
        const string Insert =
            "INSERT INTO messaging.processed_integration_events (consumer_name, event_id, processed_at) VALUES ($1, $2, now())";
        await _database.ExecuteAsync(Insert, "reconciliation.import-charge", eventId);
        await _database.ExecuteAsync(Insert, "closing.import-charge", eventId);

        var duplicate = () => _database.ExecuteAsync(Insert, "reconciliation.import-charge", eventId);

        (await duplicate.Should().ThrowAsync<PostgresException>()).Which.SqlState.Should().Be(PostgresErrorCodes.UniqueViolation);
    }
}
