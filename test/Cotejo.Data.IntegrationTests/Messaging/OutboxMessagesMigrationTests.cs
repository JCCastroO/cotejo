using Cotejo.Data.IntegrationTests.Infrastructure;
using Cotejo.Data.Messaging;
using Cotejo.Domain.Abstractions;
using Microsoft.EntityFrameworkCore;
using Npgsql;

namespace Cotejo.Data.IntegrationTests.Messaging;

/// <summary>
/// Task #28: the first migration creates <c>messaging.outbox_messages</c> with its partial index, and
/// keeps the migrations history in schema <c>messaging</c>. Each test migrates a fresh database of
/// the shared PostgreSQL container, through a context built from <see cref="DbContextOptions{TContext}"/>.
/// </summary>
[Collection(PostgreSqlCollection.Name)]
public sealed class OutboxMessagesMigrationTests(PostgreSqlFixture postgres) : IAsyncLifetime
{
    private const string ExpectedIndexDefinition =
        "CREATE INDEX ix_outbox_messages_next_attempt_at ON messaging.outbox_messages USING btree (next_attempt_at) "
        + "WHERE ((processed_at IS NULL) AND (dead_at IS NULL))";

    private readonly string _databaseName = $"outbox_{Guid.NewGuid():N}";
    private string _connectionString = string.Empty;

    public async Task InitializeAsync()
    {
        await using (var admin = new NpgsqlConnection(postgres.ConnectionString))
        {
            await admin.OpenAsync();
            await using var create = new NpgsqlCommand($"CREATE DATABASE \"{_databaseName}\"", admin);
            await create.ExecuteNonQueryAsync();
        }

        _connectionString = new NpgsqlConnectionStringBuilder(postgres.ConnectionString)
        {
            Database = _databaseName,
        }.ConnectionString;

        await using var context = CreateContext();
        await context.Database.MigrateAsync();
    }

    public async Task DisposeAsync()
    {
        NpgsqlConnection.ClearAllPools();
        await using var admin = new NpgsqlConnection(postgres.ConnectionString);
        await admin.OpenAsync();
        await using var drop = new NpgsqlCommand($"DROP DATABASE IF EXISTS \"{_databaseName}\" WITH (FORCE)", admin);
        await drop.ExecuteNonQueryAsync();
    }

    [Fact]
    public async Task Migrate_creates_outbox_messages_with_the_expected_columns()
    {
        var columns = await QueryAsync(
            """
            SELECT column_name, data_type, is_nullable, column_default, is_identity
            FROM information_schema.columns
            WHERE table_schema = 'messaging' AND table_name = 'outbox_messages'
            """,
            reader => new Column(
                reader.GetString(0),
                reader.GetString(1),
                reader.GetString(2) == "YES",
                reader.IsDBNull(3) ? null : reader.GetString(3),
                reader.GetString(4) == "YES"));

        columns.Should().BeEquivalentTo(
        [
            new Column("id", "uuid", Nullable: false, Default: null, Identity: false),
            new Column("tenant_id", "uuid", Nullable: false, Default: null, Identity: false),
            new Column("aggregate_type", "text", Nullable: false, Default: null, Identity: false),
            new Column("aggregate_id", "uuid", Nullable: false, Default: null, Identity: false),
            new Column("type", "text", Nullable: false, Default: null, Identity: false),
            new Column("payload", "jsonb", Nullable: false, Default: null, Identity: false),
            new Column("traceparent", "text", Nullable: true, Default: null, Identity: false),
            new Column("created_at", "timestamp with time zone", Nullable: false, Default: null, Identity: false),
            new Column("processed_at", "timestamp with time zone", Nullable: true, Default: null, Identity: false),
            new Column("attempts", "integer", Nullable: false, Default: "0", Identity: false),
            new Column("next_attempt_at", "timestamp with time zone", Nullable: false, Default: "now()", Identity: false),
            new Column("last_error", "text", Nullable: true, Default: null, Identity: false),
            new Column("dead_at", "timestamp with time zone", Nullable: true, Default: null, Identity: false),
        ]);
    }

    [Fact]
    public async Task Migrate_makes_id_the_primary_key()
    {
        var keyColumns = await QueryAsync(
            """
            SELECT tc.constraint_name, kcu.column_name
            FROM information_schema.table_constraints tc
            JOIN information_schema.key_column_usage kcu
              ON kcu.constraint_schema = tc.constraint_schema AND kcu.constraint_name = tc.constraint_name
            WHERE tc.table_schema = 'messaging' AND tc.table_name = 'outbox_messages'
              AND tc.constraint_type = 'PRIMARY KEY'
            """,
            reader => (Name: reader.GetString(0), Column: reader.GetString(1)));

        keyColumns.Should().Equal(("pk_outbox_messages", "id"));
    }

    [Fact]
    public async Task Migrate_creates_the_partial_index_on_next_attempt_at()
    {
        var indexes = await QueryAsync(
            """
            SELECT indexname, indexdef
            FROM pg_indexes
            WHERE schemaname = 'messaging' AND tablename = 'outbox_messages'
            """,
            reader => (Name: reader.GetString(0), Definition: reader.GetString(1)));

        indexes.Should().ContainSingle(index => index.Name == "ix_outbox_messages_next_attempt_at")
            .Which.Definition.Should().Be(ExpectedIndexDefinition);
        indexes.Select(index => index.Name).Should().BeEquivalentTo("pk_outbox_messages", "ix_outbox_messages_next_attempt_at");
    }

    [Fact]
    public async Task Migrate_keeps_the_history_table_in_schema_messaging()
    {
        var schemas = await QueryAsync(
            "SELECT table_schema FROM information_schema.tables WHERE table_name = '__EFMigrationsHistory'",
            reader => reader.GetString(0));

        schemas.Should().Equal(CotejoDbContextOptions.MigrationsHistorySchema);
        CotejoDbContextOptions.MigrationsHistorySchema.Should().Be("messaging");
    }

    [Fact]
    public async Task Running_the_migrations_again_is_a_no_op()
    {
        await using var context = CreateContext();
        var historyBefore = await ReadHistoryAsync();

        await context.Database.MigrateAsync();

        (await ReadHistoryAsync()).Should().Equal(historyBefore);
        historyBefore.Should().Equal(context.Database.GetMigrations());
        (await context.Database.GetPendingMigrationsAsync()).Should().BeEmpty();
    }

    [Fact]
    public async Task The_committed_migrations_match_the_model()
    {
        await using var context = CreateContext();

        context.Database.HasPendingModelChanges().Should().BeFalse(
            "the model changed without a migration; run dotnet ef migrations add");
    }

    [Fact]
    public async Task A_new_message_keeps_its_application_id_and_gets_the_database_defaults()
    {
        var id = EntityId.New();
        var createdAt = new DateTimeOffset(2026, 12, 4, 10, 30, 0, TimeSpan.Zero);
        await using (var context = CreateContext())
        {
            context.Set<OutboxMessage>().Add(new OutboxMessage(
                id,
                tenantId: EntityId.New(),
                aggregateType: "Charge",
                aggregateId: EntityId.New(),
                type: "ledger.charge-recorded.v1",
                payload: """{"amount": 10}""",
                traceParent: null,
                createdAt: createdAt));
            await context.SaveChangesAsync();
        }

        var rows = await QueryAsync(
            """
            SELECT id, attempts, next_attempt_at <= now(), processed_at IS NULL, dead_at IS NULL, created_at
            FROM messaging.outbox_messages
            """,
            reader => (
                Id: reader.GetGuid(0),
                Attempts: reader.GetInt32(1),
                Due: reader.GetBoolean(2),
                Pending: reader.GetBoolean(3),
                Alive: reader.GetBoolean(4),
                CreatedAt: reader.GetFieldValue<DateTimeOffset>(5)));

        rows.Should().Equal((id, 0, true, true, true, createdAt));
    }

    private CotejoDbContext CreateContext() =>
        new(new DbContextOptionsBuilder<CotejoDbContext>()
            .UseNpgsql(_connectionString, CotejoDbContextOptions.ConfigureNpgsql)
            .Options);

    private Task<List<string>> ReadHistoryAsync() =>
        QueryAsync(
            "SELECT \"MigrationId\" FROM messaging.\"__EFMigrationsHistory\" ORDER BY \"MigrationId\"",
            reader => reader.GetString(0));

    private async Task<List<T>> QueryAsync<T>(string sql, Func<NpgsqlDataReader, T> read)
    {
        await using var connection = new NpgsqlConnection(_connectionString);
        await connection.OpenAsync();
        await using var command = new NpgsqlCommand(sql, connection);
        await using var reader = await command.ExecuteReaderAsync();

        var rows = new List<T>();
        while (await reader.ReadAsync())
        {
            rows.Add(read(reader));
        }

        return rows;
    }

    private sealed record Column(string Name, string Type, bool Nullable, string? Default, bool Identity);
}
