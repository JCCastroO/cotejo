using Testcontainers.PostgreSql;

namespace Cotejo.Data.IntegrationTests.Infrastructure;

/// <summary>
/// Starts one PostgreSQL container for every test in <see cref="PostgreSqlCollection"/> and exposes
/// its connection string. Put all Data integration tests in that collection so the run shares a
/// single container.
/// </summary>
public sealed class PostgreSqlFixture : IAsyncLifetime
{
    /// <summary>
    /// Same image and tag the Aspire AppHost uses by default (Aspire.Hosting.PostgreSQL 17.0.1).
    /// Update both together (ADR-0005: images pinned to the versions used by the AppHost).
    /// </summary>
    public const string Image = "docker.io/library/postgres:18.6";

    /// <summary>
    /// Upper bound for creating and starting the container, including a first-time image pull.
    /// A missing Docker endpoint fails immediately; this only stops an unresponsive engine from hanging the run.
    /// </summary>
    public static readonly TimeSpan StartupTimeout = TimeSpan.FromMinutes(3);

    private PostgreSqlContainer? _container;

    public string ConnectionString => _container?.GetConnectionString()
        ?? throw new InvalidOperationException("The PostgreSQL container has not been started.");

    public async Task InitializeAsync()
    {
        _container = await DockerGuard.StartAsync(StartContainerAsync, StartupTimeout);
    }

    public async Task DisposeAsync()
    {
        if (_container is not null)
        {
            await _container.DisposeAsync();
        }
    }

    private static async Task<PostgreSqlContainer> StartContainerAsync(CancellationToken cancellationToken)
    {
        // Build() checks the Docker endpoint, so it runs inside the guard as well.
        var container = new PostgreSqlBuilder(Image).Build();

        try
        {
            await container.StartAsync(cancellationToken);
            return container;
        }
        catch
        {
            await container.DisposeAsync();
            throw;
        }
    }
}

[CollectionDefinition(Name)]
public sealed class PostgreSqlCollection : ICollectionFixture<PostgreSqlFixture>
{
    public const string Name = "PostgreSQL";
}
