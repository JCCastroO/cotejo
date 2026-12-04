using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Npgsql;

namespace Cotejo.Data.IntegrationTests;

// Builds the context only, never opens a connection, so these tests need no Docker. The tests that
// change the ConnectionStrings__cotejo environment variable are in this class only, and xUnit runs
// the tests of one class one after the other, so nothing else observes the change.
public sealed class CotejoDesignTimeDbContextFactoryTests : IDisposable
{
    private readonly string? _originalConnectionString =
        Environment.GetEnvironmentVariable(CotejoDesignTimeDbContextFactory.ConnectionStringEnvironmentVariable);

    public void Dispose() =>
        Environment.SetEnvironmentVariable(
            CotejoDesignTimeDbContextFactory.ConnectionStringEnvironmentVariable,
            _originalConnectionString);

    [Fact]
    public void The_environment_variable_is_the_Aspire_connection_string_of_the_cotejo_database()
    {
        CotejoDesignTimeDbContextFactory.ConnectionStringEnvironmentVariable
            .Should().Be($"ConnectionStrings__{DependencyInjection.ConnectionName}");
    }

    [Fact]
    public void CreateDbContext_uses_the_local_placeholder_when_the_environment_variable_is_not_set()
    {
        Environment.SetEnvironmentVariable(CotejoDesignTimeDbContextFactory.ConnectionStringEnvironmentVariable, null);

        using var context = new CotejoDesignTimeDbContextFactory().CreateDbContext([]);

        context.Database.ProviderName.Should().Be("Npgsql.EntityFrameworkCore.PostgreSQL");
        context.Database.GetConnectionString().Should().Be(CotejoDesignTimeDbContextFactory.PlaceholderConnectionString);
    }

    [Fact]
    public void The_placeholder_points_to_a_local_database_and_carries_no_password()
    {
        var placeholder = new NpgsqlConnectionStringBuilder(CotejoDesignTimeDbContextFactory.PlaceholderConnectionString);

        placeholder.Host.Should().Be("localhost");
        placeholder.Database.Should().Be(DependencyInjection.ConnectionName);
        placeholder.Password.Should().BeNull();
    }

    [Fact]
    public void CreateDbContext_uses_the_environment_variable_when_it_is_set()
    {
        const string fromEnvironment = "Host=db.example;Port=5433;Database=cotejo_ci;Username=ci";
        Environment.SetEnvironmentVariable(CotejoDesignTimeDbContextFactory.ConnectionStringEnvironmentVariable, fromEnvironment);

        using var context = new CotejoDesignTimeDbContextFactory().CreateDbContext([]);

        context.Database.GetConnectionString().Should().Be(fromEnvironment);
    }

    [Fact]
    public void CreateDbContext_keeps_the_migrations_history_in_schema_messaging()
    {
        using var context = new CotejoDesignTimeDbContextFactory().CreateDbContext([]);

        var relational = RelationalOptionsExtension.Extract(context.GetService<IDbContextOptions>());
        relational.MigrationsHistoryTableSchema.Should().Be("messaging");
        relational.MigrationsHistoryTableName.Should().Be(CotejoDbContextOptions.MigrationsHistoryTable);
    }
}
