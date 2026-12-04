using Testcontainers.RabbitMq;

namespace Cotejo.Transport.IntegrationTests.Infrastructure;

/// <summary>
/// Starts one RabbitMQ container for every test in <see cref="RabbitMqCollection"/> and exposes
/// its AMQP connection string. Put all Transport integration tests in that collection so the run
/// shares a single container.
/// </summary>
public sealed class RabbitMqFixture : IAsyncLifetime
{
    /// <summary>
    /// Same image and tag the Aspire AppHost uses by default (Aspire.Hosting.RabbitMQ 17.0.1,
    /// without the management plugin). Update both together (ADR-0005: images pinned to the
    /// versions used by the AppHost).
    /// </summary>
    public const string Image = "docker.io/library/rabbitmq:4.4";

    /// <summary>
    /// Upper bound for creating and starting the container, including a first-time image pull.
    /// A missing Docker endpoint fails immediately; this only stops an unresponsive engine or a
    /// stalled pull from hanging the run.
    /// </summary>
    public static readonly TimeSpan StartupTimeout = TimeSpan.FromMinutes(3);

    private RabbitMqContainer? _container;

    /// <summary>AMQP URI (amqp://user:password@host:port/) for the running container.</summary>
    public string ConnectionString => _container?.GetConnectionString()
        ?? throw new InvalidOperationException("The RabbitMQ container has not been started.");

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

    private static async Task<RabbitMqContainer> StartContainerAsync(CancellationToken cancellationToken)
    {
        // Build() checks the Docker endpoint, so it runs inside the guard as well.
        var container = new RabbitMqBuilder(Image).Build();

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
public sealed class RabbitMqCollection : ICollectionFixture<RabbitMqFixture>
{
    public const string Name = "RabbitMQ";
}
