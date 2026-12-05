using Cotejo.Data.IntegrationTests.Infrastructure;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Hosting;
using Npgsql;

namespace Cotejo.Data.IntegrationTests;

/// <summary>
/// Task #55 (ADR-0008 section 9): <c>ApplyCotejoMigrationsAsync</c> migrates only when
/// <c>Database:MigrateOnStartup</c> is <c>true</c> and the environment is Development, through the
/// advisory-locked <see cref="CotejoMigrations.MigrateCotejoDatabaseAsync"/>.
/// </summary>
[Collection(PostgreSqlCollection.Name)]
public sealed class ApplyCotejoMigrationsTests(PostgreSqlFixture postgres) : IAsyncLifetime
{
    private readonly string _databaseName = $"startup_{Guid.NewGuid():N}";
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
    public async Task Development_with_the_flag_on_applies_the_migrations()
    {
        using var host = BuildHost(Environments.Development, "true");

        await host.ApplyCotejoMigrationsAsync();

        (await TableCountAsync("messaging")).Should().BeGreaterThan(0);
        (await HistoryAsync()).Should().NotBeEmpty();
    }

    [Theory]
    [InlineData(null)]
    [InlineData("false")]
    public async Task Development_without_the_flag_applies_nothing(string? flag)
    {
        using var host = BuildHost(Environments.Development, flag);

        await host.ApplyCotejoMigrationsAsync();

        await AssertNothingAppliedAsync();
    }

    [Theory]
    [InlineData("Production")]
    [InlineData("Staging")]
    public async Task Other_environments_apply_nothing_even_with_the_flag_on(string environment)
    {
        using var host = BuildHost(environment, "true");

        await host.ApplyCotejoMigrationsAsync();

        await AssertNothingAppliedAsync();
    }

    [Fact]
    public async Task Two_hosts_starting_together_apply_each_migration_once()
    {
        using var first = BuildHost(Environments.Development, "true");
        using var second = BuildHost(Environments.Development, "true");

        await Task.WhenAll(first.ApplyCotejoMigrationsAsync(), second.ApplyCotejoMigrationsAsync());

        var history = await HistoryAsync();
        history.Should().NotBeEmpty();
        history.Should().OnlyHaveUniqueItems();
        (await CountAdvisoryLocksAsync()).Should().Be(0);
    }

    [Fact]
    public async Task A_null_host_is_rejected()
    {
        var act = () => ((IHost)null!).ApplyCotejoMigrationsAsync();

        await act.Should().ThrowAsync<ArgumentNullException>();
    }

    private IHost BuildHost(string environment, string? flag)
    {
        var builder = Host.CreateApplicationBuilder(new HostApplicationBuilderSettings
        {
            EnvironmentName = environment,
            DisableDefaults = true,
        });
        var settings = new Dictionary<string, string?>
        {
            [$"ConnectionStrings:{DependencyInjection.ConnectionName}"] = _connectionString,
        };
        if (flag is not null)
        {
            settings["Database:MigrateOnStartup"] = flag;
        }

        builder.Configuration.AddInMemoryCollection(settings);
        builder.AddData();
        return builder.Build();
    }

    private async Task AssertNothingAppliedAsync()
    {
        (await TableCountAsync("messaging")).Should().Be(0);
        (await ScalarAsync("SELECT count(*) FROM information_schema.schemata WHERE schema_name = 'messaging'")).Should().Be(0);
    }

    private async Task<long> TableCountAsync(string schema) =>
        await ScalarAsync($"SELECT count(*) FROM information_schema.tables WHERE table_schema = '{schema}'");

    private Task<long> CountAdvisoryLocksAsync() =>
        ScalarAsync("SELECT count(*) FROM pg_locks WHERE locktype = 'advisory' AND database = (SELECT oid FROM pg_database WHERE datname = current_database())");

    private async Task<long> ScalarAsync(string sql)
    {
        await using var connection = new NpgsqlConnection(_connectionString);
        await connection.OpenAsync();
        await using var command = new NpgsqlCommand(sql, connection);
        return (long)(await command.ExecuteScalarAsync())!;
    }

    private async Task<List<string>> HistoryAsync()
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
