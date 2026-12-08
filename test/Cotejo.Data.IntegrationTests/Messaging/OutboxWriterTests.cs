using Cotejo.Application.Abstractions.Messaging;
using Cotejo.Application.Ledger.IntegrationEvents;
using Cotejo.Data.IntegrationTests.Infrastructure;
using Cotejo.Data.IntegrationTests.Messaging.Fixtures;
using Cotejo.Data.Messaging;
using Cotejo.Domain.Abstractions;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Npgsql;

namespace Cotejo.Data.IntegrationTests.Messaging;

/// <summary>
/// Task #29: <see cref="OutboxWriter"/> writes the outbox row in the same unit of work as the business
/// change. Each test migrates a fresh database of the shared PostgreSQL container and adds the
/// test-only <see cref="TestBusinessRow"/> table with raw SQL.
/// </summary>
[Collection(PostgreSqlCollection.Name)]
public sealed class OutboxWriterTests(PostgreSqlFixture postgres) : IAsyncLifetime
{
    private static readonly Guid Tenant = Guid.CreateVersion7();

    private static readonly DateTimeOffset Now = new(2026, 12, 4, 10, 30, 15, 123, TimeSpan.Zero);

    private readonly string _databaseName = $"outbox_writer_{Guid.NewGuid():N}";
    private readonly IntegrationEventRegistry _registry = TestOutboxEvents.CreateRegistry();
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

        // Migrate with the production model only; the test table is added with raw SQL below.
        await using (var context = new CotejoDbContext(new DbContextOptionsBuilder<CotejoDbContext>()
            .UseNpgsql(_connectionString, CotejoDbContextOptions.ConfigureNpgsql)
            .Options))
        {
            await context.Database.MigrateAsync();
        }

        await ExecuteAsync(TestBusinessRow.CreateTableSql);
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
    public async Task Business_change_and_enqueued_event_commit_together_in_one_SaveChanges()
    {
        var evt = NewEvent();
        var aggregateId = EntityId.New();
        await using (var context = CreateContext())
        {
            context.Add(new TestBusinessRow(aggregateId, "charge 42"));
            CreateWriter(context).Enqueue(evt, "Charge", aggregateId);

            await context.SaveChangesAsync();
        }

        (await CountBusinessRowsAsync()).Should().Be(1);
        var rows = await ReadOutboxAsync();
        rows.Should().ContainSingle();
        var row = rows[0];
        row.TenantId.Should().Be(evt.TenantId);
        row.AggregateType.Should().Be("Charge");
        row.AggregateId.Should().Be(aggregateId);
        row.Type.Should().Be(TestOutboxEvents.ChargeRecordedName);
        row.CreatedAt.Should().Be(Now);
        row.NextAttemptAt.Should().Be(Now);
        row.Attempts.Should().Be(0);
        row.ProcessedAt.Should().BeNull();
        row.DeadAt.Should().BeNull();
        (await ReadOutboxIdsAsync()).Should().Equal(evt.EventId);
    }

    [Fact]
    public async Task Enqueue_of_the_same_event_twice_in_one_unit_of_work_commits_one_row()
    {
        var evt = NewEvent();
        await using (var context = CreateContext())
        {
            var writer = CreateWriter(context);
            writer.Enqueue(evt, "Charge", EntityId.New());

            var act = () => writer.Enqueue(evt, "Charge", EntityId.New());

            act.Should().Throw<InvalidOperationException>().WithMessage("*already enqueued in this unit of work*");
            await context.SaveChangesAsync();
        }

        (await ReadOutboxIdsAsync()).Should().Equal(evt.EventId);
    }

    [Fact]
    public async Task Enqueue_of_an_already_committed_event_fails_on_SaveChanges_and_commits_nothing_more()
    {
        var evt = NewEvent();
        await using (var context = CreateContext())
        {
            CreateWriter(context).Enqueue(evt, "Charge", EntityId.New());
            await context.SaveChangesAsync();
        }

        var aggregateId = EntityId.New();
        await using (var context = CreateContext())
        {
            context.Add(new TestBusinessRow(aggregateId, "charge 43"));
            CreateWriter(context).Enqueue(evt, "Charge", aggregateId);

            var act = () => context.SaveChangesAsync();

            (await act.Should().ThrowAsync<DbUpdateException>())
                .WithInnerException<PostgresException>()
                .Which.SqlState.Should().Be(PostgresErrorCodes.UniqueViolation);
        }

        (await ReadOutboxIdsAsync()).Should().Equal(evt.EventId);
        (await CountBusinessRowsAsync()).Should().Be(0, "the business change rolls back with the duplicate event");
    }

    [Fact]
    public async Task Explicit_transaction_inside_the_execution_strategy_rolled_back_leaves_no_rows()
    {
        await using (var context = CreateContext())
        {
            var strategy = context.Database.CreateExecutionStrategy();
            strategy.RetriesOnFailure.Should().BeTrue("the test mirrors the Aspire retrying strategy");

            await strategy.ExecuteAsync(async () =>
            {
                await using var transaction = await context.Database.BeginTransactionAsync();
                var aggregateId = EntityId.New();
                context.Add(new TestBusinessRow(aggregateId, "charge 42"));
                CreateWriter(context).Enqueue(NewEvent(), "Charge", aggregateId);

                await context.SaveChangesAsync();
                await transaction.RollbackAsync();
            });
        }

        (await CountBusinessRowsAsync()).Should().Be(0);
        (await ReadOutboxAsync()).Should().BeEmpty();
    }

    [Fact]
    public async Task Enqueue_without_SaveChanges_writes_nothing()
    {
        await using (var context = CreateContext())
        {
            CreateWriter(context).Enqueue(NewEvent(), "Charge", EntityId.New());
        }

        (await ReadOutboxAsync()).Should().BeEmpty();
    }

    [Fact]
    public async Task Stored_jsonb_payload_deserializes_through_the_registry_to_an_equal_event()
    {
        var evt = NewEvent();
        await using (var context = CreateContext())
        {
            CreateWriter(context).Enqueue(evt, "Charge", EntityId.New());
            await context.SaveChangesAsync();
        }

        var row = (await ReadOutboxAsync()).Should().ContainSingle().Subject;
        var result = _registry.Deserialize(row.Type, row.Payload);

        result.IsSuccess.Should().BeTrue();
        result.Value.Should().Be(evt);
    }

    private static OutboxWriterTestChargeRecorded NewEvent() =>
        new(
            EventId: EntityId.New(),
            OccurredAt: new DateTimeOffset(2026, 12, 4, 7, 30, 0, TimeSpan.FromHours(-3)),
            TenantId: Tenant,
            ChargeId: "ch_42",
            Amount: 1234.56m);

    private OutboxWriter CreateWriter(CotejoDbContext context) =>
        new(context, _registry, new FixedTimeProvider(Now), new FixedTenantContext(Tenant), new FixedActor(null));

    // Same provider options as AddData (history in schema messaging, retrying strategy like Aspire),
    // plus the test-only business table in the model.
    private CotejoDbContext CreateContext() =>
        new(new DbContextOptionsBuilder<CotejoDbContext>()
            .UseNpgsql(_connectionString, npgsql =>
            {
                CotejoDbContextOptions.ConfigureNpgsql(npgsql);
                npgsql.EnableRetryOnFailure();
            })
            .ReplaceService<IModelCustomizer, TestBusinessModelCustomizer>()
            .Options);

    private async Task<long> CountBusinessRowsAsync() =>
        (await QueryAsync(
            $"SELECT count(*) FROM {TestBusinessRow.Schema}.{TestBusinessRow.Table}",
            reader => reader.GetInt64(0)))[0];

    private Task<List<Guid>> ReadOutboxIdsAsync() =>
        QueryAsync("SELECT id FROM messaging.outbox_messages", reader => reader.GetGuid(0));

    private Task<List<OutboxRow>> ReadOutboxAsync() =>
        QueryAsync(
            """
            SELECT tenant_id, aggregate_type, aggregate_id, type, payload::text, traceparent, created_at,
                   next_attempt_at, attempts, processed_at, dead_at
            FROM messaging.outbox_messages
            """,
            reader => new OutboxRow(
                reader.GetGuid(0),
                reader.GetString(1),
                reader.GetGuid(2),
                reader.GetString(3),
                reader.GetString(4),
                reader.IsDBNull(5) ? null : reader.GetString(5),
                reader.GetFieldValue<DateTimeOffset>(6),
                reader.GetFieldValue<DateTimeOffset>(7),
                reader.GetInt32(8),
                reader.IsDBNull(9) ? null : reader.GetFieldValue<DateTimeOffset>(9),
                reader.IsDBNull(10) ? null : reader.GetFieldValue<DateTimeOffset>(10)));

    private async Task ExecuteAsync(string sql)
    {
        await using var connection = new NpgsqlConnection(_connectionString);
        await connection.OpenAsync();
        await using var command = new NpgsqlCommand(sql, connection);
        await command.ExecuteNonQueryAsync();
    }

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

    private sealed record OutboxRow(
        Guid TenantId,
        string AggregateType,
        Guid AggregateId,
        string Type,
        string Payload,
        string? TraceParent,
        DateTimeOffset CreatedAt,
        DateTimeOffset NextAttemptAt,
        int Attempts,
        DateTimeOffset? ProcessedAt,
        DateTimeOffset? DeadAt);
}
