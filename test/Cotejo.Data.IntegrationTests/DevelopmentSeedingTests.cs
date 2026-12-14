using Cotejo.Data.IntegrationTests.Infrastructure;
using Cotejo.Data.IntegrationTests.Messaging.Fixtures;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Npgsql;

namespace Cotejo.Data.IntegrationTests;

/// <summary>
/// Task #56 (ADR-0008 section 9): <c>ApplyCotejoMigrationsAsync</c> seeds the messaging tables after a
/// successful migration, only in Development with both <c>Database:MigrateOnStartup</c> and
/// <c>Database:SeedOnStartup</c> on. Each test gets its own database.
/// </summary>
[Collection(PostgreSqlCollection.Name)]
public sealed class DevelopmentSeedingTests(PostgreSqlFixture postgres) : IAsyncLifetime
{
    private readonly string _databaseName = $"seed_{Guid.NewGuid():N}";
    private string _connectionString = string.Empty;

    public async Task InitializeAsync()
    {
        await using var admin = new NpgsqlConnection(postgres.ConnectionString);
        await admin.OpenAsync();
        await using var create = new NpgsqlCommand($"CREATE DATABASE \"{_databaseName}\"", admin);
        await create.ExecuteNonQueryAsync();

        _connectionString = new NpgsqlConnectionStringBuilder(postgres.ConnectionString) { Database = _databaseName }.ConnectionString;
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
    public async Task Seeds_outbox_rows_in_three_states_and_matching_consumer_rows_after_migrating()
    {
        using var host = BuildHost(Environments.Development, "true", "true");

        await host.ApplyCotejoMigrationsAsync();

        var outbox = await QueryAsync(
            "SELECT id, type, aggregate_type, tenant_id, processed_at, dead_at, next_attempt_at FROM messaging.outbox_messages ORDER BY id",
            r => (Id: r.GetGuid(0), Type: r.GetString(1), Aggregate: r.GetString(2), Tenant: r.GetGuid(3),
                Processed: r.IsDBNull(4) ? (DateTimeOffset?)null : r.GetFieldValue<DateTimeOffset>(4),
                Dead: r.IsDBNull(5) ? (DateTimeOffset?)null : r.GetFieldValue<DateTimeOffset>(5),
                Next: r.GetFieldValue<DateTimeOffset>(6)));

        outbox.Should().HaveCount(3);
        outbox.Should().OnlyContain(row => row.Type.StartsWith("devseed.", StringComparison.Ordinal)
            && row.Aggregate == "DevSeed"
            && row.Tenant == new Guid("00000000-5eed-0000-0000-000000000001")
            && row.Id.ToString().StartsWith("00000000-5eed-", StringComparison.Ordinal));
        outbox.Count(row => row.Processed is not null).Should().Be(1);
        outbox.Count(row => row.Dead is not null).Should().Be(1);
        var pending = outbox.Single(row => row.Processed is null && row.Dead is null);
        pending.Next.Should().Be(new DateTimeOffset(2100, 1, 1, 0, 0, 0, TimeSpan.Zero));

        var consumers = await QueryAsync(
            "SELECT consumer_name, event_id FROM messaging.processed_integration_events ORDER BY consumer_name",
            r => (Consumer: r.GetString(0), Event: r.GetGuid(1)));
        consumers.Should().HaveCount(2);
        consumers.Should().OnlyContain(row => row.Consumer.StartsWith("devseed.", StringComparison.Ordinal));
        consumers.Select(row => row.Event).Should().OnlyContain(id => id == new Guid("00000000-5eed-0000-0000-000000000011"));
    }

    [Fact]
    public async Task A_second_run_leaves_the_same_counts_and_contents()
    {
        using var first = BuildHost(Environments.Development, "true", "true");
        await first.ApplyCotejoMigrationsAsync();
        var before = await SnapshotAsync();

        using var second = BuildHost(Environments.Development, "true", "true");
        await second.ApplyCotejoMigrationsAsync();

        before.Should().NotBeEmpty();
        (await SnapshotAsync()).Should().Equal(before);
    }

    [Fact]
    public async Task Two_concurrent_hosts_leave_the_same_counts_without_an_exception()
    {
        using var first = BuildHost(Environments.Development, "true", "true");
        using var second = BuildHost(Environments.Development, "true", "true");

        var act = () => Task.WhenAll(first.ApplyCotejoMigrationsAsync(), second.ApplyCotejoMigrationsAsync());

        await act.Should().NotThrowAsync();
        (await CountAsync("messaging.outbox_messages")).Should().Be(3);
        (await CountAsync("messaging.processed_integration_events")).Should().Be(2);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("false")]
    public async Task With_the_seed_flag_off_or_missing_the_database_is_migrated_but_not_seeded(string? seedFlag)
    {
        using var host = BuildHost(Environments.Development, "true", seedFlag);

        await host.ApplyCotejoMigrationsAsync();

        (await CountAsync("messaging.outbox_messages")).Should().Be(0);
        (await CountAsync("messaging.processed_integration_events")).Should().Be(0);
    }

    [Fact]
    public async Task Production_with_both_flags_on_migrates_and_seeds_nothing()
    {
        using var host = BuildHost(Environments.Production, "true", "true");

        await host.ApplyCotejoMigrationsAsync();

        (await CountAsync("information_schema.schemata WHERE schema_name = 'messaging'")).Should().Be(0);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("false")]
    public async Task With_migrate_on_startup_off_nothing_is_seeded(string? migrateFlag)
    {
        using var host = BuildHost(Environments.Development, migrateFlag, "true");

        await host.ApplyCotejoMigrationsAsync();

        (await CountAsync("information_schema.schemata WHERE schema_name = 'messaging'")).Should().Be(0);
    }

    [Fact]
    public async Task Nothing_is_seeded_when_the_migration_fails()
    {
        await using (var connection = new NpgsqlConnection(_connectionString))
        {
            await connection.OpenAsync();
            // A table the first migration must create: it fails, so the seed must not run.
            await using var block = new NpgsqlCommand("CREATE SCHEMA messaging; CREATE TABLE messaging.outbox_messages (x int)", connection);
            await block.ExecuteNonQueryAsync();
        }

        using var host = BuildHost(Environments.Development, "true", "true");

        var act = () => host.ApplyCotejoMigrationsAsync();

        await act.Should().ThrowAsync<Exception>();
        (await CountAsync("messaging.outbox_messages")).Should().Be(0);
        (await CountAsync("information_schema.columns WHERE table_schema = 'messaging' AND table_name = 'processed_integration_events'")).Should().Be(0);
    }

    [Fact]
    public async Task Each_seeder_logs_its_name_and_the_rows_it_inserted()
    {
        var logs = new ListLoggerProvider();
        using var host = BuildHost(Environments.Development, "true", "true", logs);

        await host.ApplyCotejoMigrationsAsync();

        var entries = logs.Entries.Where(e => e.Properties.ContainsKey("Seeder")).ToList();
        entries.Should().OnlyContain(e => e.Level == LogLevel.Information);
        entries.ToDictionary(e => (string)e.Properties["Seeder"]!, e => (int)e.Properties["RowsInserted"]!)
            .Should().BeEquivalentTo(new Dictionary<string, int> { ["messaging"] = 5, ["tenancy"] = 2 });
    }

    [Fact]
    public async Task Seeds_tenants_A_and_B_as_Active_with_valid_fake_cnpjs()
    {
        using var host = BuildHost(Environments.Development, "true", "true");

        await host.ApplyCotejoMigrationsAsync();

        var tenants = await QueryAsync(
            "SELECT id, legal_name, cnpj, status, created_at, activated_at FROM tenancy.tenants ORDER BY id",
            r => (Id: r.GetGuid(0), Name: r.GetString(1), Cnpj: r.GetString(2), Status: r.GetString(3),
                Created: r.GetFieldValue<DateTimeOffset>(4), Activated: r.GetFieldValue<DateTimeOffset?>(5)));

        tenants.Select(t => t.Id).Should().Equal(
            new Guid("00000000-5eed-0000-0000-000000000001"),
            new Guid("00000000-5eed-0000-0000-000000000002"));
        tenants.Should().OnlyContain(t => t.Status == "Active" && t.Activated == t.Created && t.Name.Length > 0);
        tenants.Select(t => t.Cnpj).Should().Equal("11222333000181", "11444777000161");
        tenants.Select(t => Cotejo.Domain.Tenancy.Cnpj.Create(t.Cnpj).IsSuccess).Should().OnlyContain(valid => valid);
    }

    [Fact]
    public async Task The_tenant_seed_keeps_a_row_that_already_exists_and_changes_nothing_on_a_second_run()
    {
        using (var first = BuildHost(Environments.Development, "true", "true"))
        {
            await first.ApplyCotejoMigrationsAsync();
        }

        await using (var connection = new NpgsqlConnection(_connectionString))
        {
            await connection.OpenAsync();
            await using var edit = new NpgsqlCommand(
                "UPDATE tenancy.tenants SET status = 'Suspended' WHERE id = '00000000-5eed-0000-0000-000000000001'", connection);
            await edit.ExecuteNonQueryAsync();
        }

        using var second = BuildHost(Environments.Development, "true", "true");
        await second.ApplyCotejoMigrationsAsync();

        (await CountAsync("tenancy.tenants")).Should().Be(2);
        (await QueryAsync("SELECT status FROM tenancy.tenants WHERE id = '00000000-5eed-0000-0000-000000000001'", r => r.GetString(0)))
            .Should().Equal("Suspended");
    }

    [Fact]
    public async Task Two_concurrent_hosts_leave_two_tenants_without_an_exception()
    {
        using var first = BuildHost(Environments.Development, "true", "true");
        using var second = BuildHost(Environments.Development, "true", "true");

        var act = () => Task.WhenAll(first.ApplyCotejoMigrationsAsync(), second.ApplyCotejoMigrationsAsync());

        await act.Should().NotThrowAsync();
        (await CountAsync("tenancy.tenants")).Should().Be(2);
    }

    [Fact]
    public async Task Production_with_both_flags_on_seeds_no_tenants()
    {
        using var host = BuildHost(Environments.Production, "true", "true");

        await host.ApplyCotejoMigrationsAsync();

        (await CountAsync("information_schema.schemata WHERE schema_name = 'tenancy'")).Should().Be(0);
    }

    [Fact]
    public async Task With_the_seed_flag_off_the_tenants_table_is_empty()
    {
        using var host = BuildHost(Environments.Development, "true", "false");

        await host.ApplyCotejoMigrationsAsync();

        (await CountAsync("tenancy.tenants")).Should().Be(0);
    }

    [Fact]
    public async Task The_tenant_seed_logs_neither_cnpj_nor_legal_name()
    {
        var logs = new ListLoggerProvider();
        using var host = BuildHost(Environments.Development, "true", "true", logs);

        await host.ApplyCotejoMigrationsAsync();

        var names = await QueryAsync("SELECT legal_name FROM tenancy.tenants", r => r.GetString(0));
        var text = string.Join('\n', logs.Entries.Select(e => e.Message + string.Join(',', e.Properties.Values)));
        text.Should().NotContain("11222333000181").And.NotContain("11444777000161");
        names.Should().OnlyContain(name => !text.Contains(name, StringComparison.Ordinal));
    }

    [Fact]
    public async Task The_relay_claims_no_seeded_row_changes_nothing_and_logs_no_errors()
    {
        using (var seeding = BuildHost(Environments.Development, "true", "true"))
        {
            await seeding.ApplyCotejoMigrationsAsync();
        }

        var before = await SnapshotAsync();
        using var relayHost = RelayTestHost.Create(_connectionString);

        var claimed = await relayHost.Relay.ProcessBatchAsync(CancellationToken.None);

        claimed.Should().Be(0);
        (await SnapshotAsync()).Should().Equal(before);
        relayHost.Logs.Entries.Should().NotContain(e => e.Level >= LogLevel.Warning);
    }

    private IHost BuildHost(string environment, string? migrateFlag, string? seedFlag, ListLoggerProvider? logs = null)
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
        if (migrateFlag is not null)
        {
            settings["Database:MigrateOnStartup"] = migrateFlag;
        }

        if (seedFlag is not null)
        {
            settings["Database:SeedOnStartup"] = seedFlag;
        }

        builder.Configuration.AddInMemoryCollection(settings);
        if (logs is not null)
        {
            builder.Logging.AddProvider(logs);
        }

        builder.AddData();
        return builder.Build();
    }

    private async Task<List<string>> SnapshotAsync()
    {
        var outbox = await QueryAsync(
            "SELECT row(o.*)::text FROM messaging.outbox_messages o ORDER BY id", r => r.GetString(0));
        var consumers = await QueryAsync(
            "SELECT row(p.*)::text FROM messaging.processed_integration_events p ORDER BY consumer_name, event_id", r => r.GetString(0));
        return [.. outbox, .. consumers];
    }

    private async Task<long> CountAsync(string from)
    {
        var rows = await QueryAsync($"SELECT count(*) FROM {from}", r => r.GetInt64(0));
        return rows.Single();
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
}
