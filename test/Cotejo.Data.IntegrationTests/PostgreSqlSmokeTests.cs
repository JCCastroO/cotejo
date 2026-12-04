using Cotejo.Data.IntegrationTests.Infrastructure;
using Npgsql;

namespace Cotejo.Data.IntegrationTests;

[Collection(PostgreSqlCollection.Name)]
public sealed class PostgreSqlSmokeTests(PostgreSqlFixture postgres)
{
    [Fact]
    public async Task Container_accepts_connections_and_runs_SELECT_1()
    {
        await using var connection = new NpgsqlConnection(postgres.ConnectionString);
        await connection.OpenAsync();
        await using var command = new NpgsqlCommand("SELECT 1", connection);

        var result = await command.ExecuteScalarAsync();

        result.Should().Be(1);
    }

    [Fact]
    public async Task Container_runs_the_pinned_PostgreSQL_major_version()
    {
        await using var connection = new NpgsqlConnection(postgres.ConnectionString);
        await connection.OpenAsync();

        connection.PostgreSqlVersion.Major.Should().Be(18);
    }
}
