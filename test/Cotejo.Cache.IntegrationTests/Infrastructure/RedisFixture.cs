using Testcontainers.Redis;

namespace Cotejo.Cache.IntegrationTests.Infrastructure;

/// <summary>
/// Starts one Redis container for every test in <see cref="RedisCollection"/> and exposes its
/// connection string. Put all Cache integration tests in that collection so the run shares a
/// single container.
/// </summary>
public sealed class RedisFixture : IAsyncLifetime
{
    /// <summary>
    /// Same image and tag the Aspire AppHost uses by default (Aspire.Hosting.Redis 17.0.1).
    /// Update both together (ADR-0005: images pinned to the versions used by the AppHost).
    /// </summary>
    public const string Image = "docker.io/library/redis:8.10";

    /// <summary>
    /// Upper bound for creating and starting the container, including a first-time image pull.
    /// A missing Docker endpoint fails immediately; this only stops an unresponsive engine or a
    /// stalled pull from hanging the run.
    /// </summary>
    public static readonly TimeSpan StartupTimeout = TimeSpan.FromMinutes(3);

    private RedisContainer? _container;

    /// <summary>StackExchange.Redis configuration string (host:port) for the running container.</summary>
    public string ConnectionString => _container?.GetConnectionString()
        ?? throw new InvalidOperationException("The Redis container has not been started.");

    public async Task InitializeAsync()
    {
        _container = await DockerGuard.StartAsync(StartContainerAsync, StartupTimeout, Image);
    }

    public async Task DisposeAsync()
    {
        if (_container is not null)
        {
            await _container.DisposeAsync();
        }
    }

    private static async Task<RedisContainer> StartContainerAsync(CancellationToken cancellationToken)
    {
        // Build() checks the Docker endpoint, so it runs inside the guard as well.
        var container = new RedisBuilder(Image).Build();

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
public sealed class RedisCollection : ICollectionFixture<RedisFixture>
{
    public const string Name = "Redis";
}
