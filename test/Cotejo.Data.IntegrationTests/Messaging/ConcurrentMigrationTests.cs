using System.Collections.Concurrent;
using System.Data;
using Cotejo.Data.IntegrationTests.Infrastructure;
using Microsoft.EntityFrameworkCore;
using Npgsql;

namespace Cotejo.Data.IntegrationTests.Messaging;

/// <summary>
/// Two instances migrating the same database together must apply each migration once. EF Core's own
/// migration lock does not guarantee it with the Npgsql provider: its
/// <c>LOCK TABLE messaging."__EFMigrationsHistory"</c> is released when each migration's transaction
/// commits, so with two or more pending migrations a second instance can apply a migration the first one
/// is applying (task #32). <see cref="CotejoMigrations.MigrateCotejoDatabaseAsync"/> serializes whole
/// runs with a session advisory lock instead.
/// </summary>
[Collection(PostgreSqlCollection.Name)]
public sealed class ConcurrentMigrationTests(PostgreSqlFixture postgres) : IAsyncLifetime
{
    private readonly string _databaseName = $"migrate_{Guid.NewGuid():N}";
    private string _connectionString = string.Empty;

    public async Task InitializeAsync()
    {
        await using var admin = new NpgsqlConnection(postgres.ConnectionString);
        await admin.OpenAsync();
        await using var create = new NpgsqlCommand($"CREATE DATABASE \"{_databaseName}\"", admin);
        await create.ExecuteNonQueryAsync();

        _connectionString = new NpgsqlConnectionStringBuilder(postgres.ConnectionString)
        {
            Database = _databaseName,
        }.ConnectionString;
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
    public async Task Two_contexts_migrating_together_take_the_advisory_lock_and_apply_each_migration_once()
    {
        var log = new ConcurrentQueue<string>();
        await using var first = CreateContext(log);
        await using var second = CreateContext(log);
        first.Database.GetMigrations().Should().HaveCountGreaterThan(1, "the race only shows with several pending migrations");

        await Task.WhenAll(
            first.Database.MigrateCotejoDatabaseAsync(CancellationToken.None),
            second.Database.MigrateCotejoDatabaseAsync(CancellationToken.None));

        Executed(log, "pg_advisory_lock").Should().Be(2, "each run takes the session lock once");
        Executed(log, "pg_advisory_unlock").Should().Be(2, "each run releases it");
        var applied = await ReadHistoryAsync();
        applied.Should().Equal(first.Database.GetMigrations());
        (await CountAdvisoryLocksAsync()).Should().Be(0, "the lock is released when the run ends");
    }

    [Fact]
    public async Task Closes_the_connection_it_opened_and_keeps_open_a_connection_the_caller_opened()
    {
        await using var closed = CreateContext(new ConcurrentQueue<string>());
        await closed.Database.MigrateCotejoDatabaseAsync(CancellationToken.None);
        closed.Database.GetDbConnection().State.Should().Be(ConnectionState.Closed);

        await using var open = CreateContext(new ConcurrentQueue<string>());
        await open.Database.OpenConnectionAsync();
        await open.Database.MigrateCotejoDatabaseAsync(CancellationToken.None);
        open.Database.GetDbConnection().State.Should().Be(ConnectionState.Open);
        (await open.Database.GetPendingMigrationsAsync()).Should().BeEmpty();
    }

    [Fact]
    public void The_lock_key_is_a_fixed_constant() =>
        CotejoMigrations.AdvisoryLockKey.Should().Be(0x436F74656A6F4D67L, "changing it lets old and new instances migrate together");

    private static int Executed(IEnumerable<string> log, string sql) =>
        log.Count(entry => entry.Contains("Executed DbCommand", StringComparison.Ordinal) && entry.Contains(sql, StringComparison.Ordinal));

    private CotejoDbContext CreateContext(ConcurrentQueue<string> log) =>
        new(new DbContextOptionsBuilder<CotejoDbContext>()
            .UseNpgsql(_connectionString, CotejoDbContextOptions.ConfigureNpgsql)
            .LogTo(log.Enqueue, [DbLoggerCategory.Database.Command.Name])
            .Options);

    private async Task<long> CountAdvisoryLocksAsync()
    {
        await using var connection = new NpgsqlConnection(_connectionString);
        await connection.OpenAsync();
        await using var command = new NpgsqlCommand(
            "SELECT count(*) FROM pg_locks WHERE locktype = 'advisory' AND database = (SELECT oid FROM pg_database WHERE datname = current_database())",
            connection);
        return (long)(await command.ExecuteScalarAsync())!;
    }

    private async Task<List<string>> ReadHistoryAsync()
    {
        await using var connection = new NpgsqlConnection(_connectionString);
        await connection.OpenAsync();
        await using var command = new NpgsqlCommand(
            "SELECT \"MigrationId\" FROM messaging.\"__EFMigrationsHistory\" ORDER BY \"MigrationId\"", connection);
        await using var reader = await command.ExecuteReaderAsync();

        var rows = new List<string>();
        while (await reader.ReadAsync())
        {
            rows.Add(reader.GetString(0));
        }

        return rows;
    }
}
