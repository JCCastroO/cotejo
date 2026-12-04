using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Design;

namespace Cotejo.Data;

/// <summary>
/// Builds <see cref="CotejoDbContext"/> for <c>dotnet ef</c> (ADR-0008 section 9), which cannot use the
/// Api as startup project: the Aspire registration needs the AppHost connection string at host build.
/// Run <c>dotnet ef</c> with <c>Cotejo.Data</c> as both project and startup project.
/// </summary>
/// <remarks>
/// Reads <c>ConnectionStrings__cotejo</c> when set, otherwise uses <see cref="PlaceholderConnectionString"/>.
/// Adding a migration or building a bundle needs no live database.
/// </remarks>
public sealed class CotejoDesignTimeDbContextFactory : IDesignTimeDbContextFactory<CotejoDbContext>
{
    public const string ConnectionStringEnvironmentVariable = "ConnectionStrings__" + DependencyInjection.ConnectionName;

    /// <summary>A local development database; carries no credentials.</summary>
    public const string PlaceholderConnectionString = "Host=localhost;Port=5432;Database=cotejo;Username=postgres";

    public CotejoDbContext CreateDbContext(string[] args)
    {
        var connectionString = Environment.GetEnvironmentVariable(ConnectionStringEnvironmentVariable);
        if (string.IsNullOrWhiteSpace(connectionString))
        {
            connectionString = PlaceholderConnectionString;
        }

        var options = new DbContextOptionsBuilder<CotejoDbContext>()
            .UseNpgsql(connectionString, CotejoDbContextOptions.ConfigureNpgsql)
            .Options;

        return new CotejoDbContext(options);
    }
}
