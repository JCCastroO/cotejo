using Microsoft.EntityFrameworkCore;
using Npgsql;

namespace Cotejo.Data.IntegrationTests.Messaging.Fixtures;

/// <summary>
/// A fresh database of the shared PostgreSQL container, migrated with the production model, plus raw
/// SQL helpers. Dropped (with its connections) on dispose.
/// </summary>
public sealed class MigratedDatabase : IAsyncDisposable
{
    private readonly string _adminConnectionString;
    private readonly string _databaseName;

    private MigratedDatabase(string adminConnectionString, string databaseName, string connectionString)
    {
        _adminConnectionString = adminConnectionString;
        _databaseName = databaseName;
        ConnectionString = connectionString;
    }

    public string ConnectionString { get; }

    public static async Task<MigratedDatabase> CreateAsync(string adminConnectionString, string namePrefix)
    {
        var databaseName = $"{namePrefix}_{Guid.NewGuid():N}";
        await using (var admin = new NpgsqlConnection(adminConnectionString))
        {
            await admin.OpenAsync();
            await using var create = new NpgsqlCommand($"CREATE DATABASE \"{databaseName}\"", admin);
            await create.ExecuteNonQueryAsync();
        }

        var connectionString = new NpgsqlConnectionStringBuilder(adminConnectionString) { Database = databaseName }.ConnectionString;
        await using (var context = new CotejoDbContext(new DbContextOptionsBuilder<CotejoDbContext>()
            .UseNpgsql(connectionString, CotejoDbContextOptions.ConfigureNpgsql)
            .Options))
        {
            await context.Database.MigrateCotejoDatabaseAsync(CancellationToken.None);
        }

        return new MigratedDatabase(adminConnectionString, databaseName, connectionString);
    }

    public async ValueTask DisposeAsync()
    {
        NpgsqlConnection.ClearAllPools();
        await using var admin = new NpgsqlConnection(_adminConnectionString);
        await admin.OpenAsync();
        await using var drop = new NpgsqlCommand($"DROP DATABASE IF EXISTS \"{_databaseName}\" WITH (FORCE)", admin);
        await drop.ExecuteNonQueryAsync();
    }

    public async Task ExecuteAsync(string sql, params object[] parameters)
    {
        await using var connection = new NpgsqlConnection(ConnectionString);
        await connection.OpenAsync();
        await using var command = new NpgsqlCommand(sql, connection);
        foreach (var parameter in parameters)
        {
            command.Parameters.Add(new NpgsqlParameter { Value = parameter });
        }

        await command.ExecuteNonQueryAsync();
    }

    public async Task<List<T>> QueryAsync<T>(string sql, Func<NpgsqlDataReader, T> read)
    {
        await using var connection = new NpgsqlConnection(ConnectionString);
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

    /// <summary>Every outbox row's relay state, in <c>ORDER BY id</c> order.</summary>
    public Task<List<OutboxState>> ReadOutboxStatesAsync() =>
        QueryAsync(
            "SELECT id, type, processed_at, attempts, last_error, next_attempt_at, dead_at FROM messaging.outbox_messages ORDER BY id",
            reader => new OutboxState(
                reader.GetGuid(0),
                reader.GetString(1),
                reader.IsDBNull(2) ? null : reader.GetFieldValue<DateTimeOffset>(2),
                reader.GetInt32(3),
                reader.IsDBNull(4) ? null : reader.GetString(4),
                reader.GetFieldValue<DateTimeOffset>(5),
                reader.IsDBNull(6) ? null : reader.GetFieldValue<DateTimeOffset>(6)));
}

public sealed record OutboxState(
    Guid Id,
    string Type,
    DateTimeOffset? ProcessedAt,
    int Attempts,
    string? LastError,
    DateTimeOffset NextAttemptAt,
    DateTimeOffset? DeadAt);
