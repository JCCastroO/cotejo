using System.Collections.Concurrent;
using Cotejo.Data.IntegrationTests.Infrastructure;
using Microsoft.EntityFrameworkCore;
using Npgsql;

namespace Cotejo.Data.IntegrationTests.Messaging;

/// <summary>
/// ADR-0008 section 9 asked the first migration task to verify that the Npgsql provider supports the
/// EF Core 9+ migration lock, so two instances migrating together apply each migration once.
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
    public async Task Two_contexts_migrating_together_take_the_history_lock_and_apply_each_migration_once()
    {
        var log = new ConcurrentQueue<string>();
        await using var first = CreateContext(log);
        await using var second = CreateContext(log);

        await Task.WhenAll(first.Database.MigrateAsync(), second.Database.MigrateAsync());

        log.Should().Contain(entry => entry.Contains(
            "LOCK TABLE messaging.\"__EFMigrationsHistory\" IN ACCESS EXCLUSIVE MODE", StringComparison.Ordinal));
        var applied = await ReadHistoryAsync();
        applied.Should().Equal(first.Database.GetMigrations());
    }

    private CotejoDbContext CreateContext(ConcurrentQueue<string> log) =>
        new(new DbContextOptionsBuilder<CotejoDbContext>()
            .UseNpgsql(_connectionString, CotejoDbContextOptions.ConfigureNpgsql)
            .LogTo(log.Enqueue, [DbLoggerCategory.Database.Command.Name])
            .Options);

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
