using DotNet.Testcontainers.Containers;
using Testcontainers.PostgreSql;
using Testcontainers.RabbitMq;
using Testcontainers.Redis;

namespace Cotejo.Api.IntegrationTests.Infrastructure;

/// <summary>
/// Starts one PostgreSQL, one Redis and one RabbitMQ container for every test in
/// <see cref="ApiCollection"/>, then exposes a <see cref="CotejoApiFactory"/> wired to them. Put all
/// Api integration tests in that collection so the run shares a single set of containers.
/// </summary>
public sealed class ApiFixture : IAsyncLifetime
{
    /// <summary>AppHost database resource read by <c>AddData()</c> (<c>ConnectionStrings:cotejo</c>).</summary>
    public const string PostgreSqlConnectionName = "cotejo";

    /// <summary>AppHost Redis resource read by <c>AddCache()</c> (<c>ConnectionStrings:cache</c>).</summary>
    public const string RedisConnectionName = "cache";

    /// <summary>AppHost RabbitMQ resource read by <c>AddTransport()</c> (<c>ConnectionStrings:messaging</c>).</summary>
    public const string RabbitMqConnectionName = "messaging";

    /// <summary>
    /// Default tags of the Aspire 17.0.1 hosting packages used by the AppHost, the same as the
    /// Data, Cache and Transport integration-test fixtures. Update all together (ADR-0005).
    /// </summary>
    public const string PostgreSqlImage = "docker.io/library/postgres:18.6";

    /// <inheritdoc cref="PostgreSqlImage"/>
    public const string RedisImage = "docker.io/library/redis:8.10";

    /// <inheritdoc cref="PostgreSqlImage"/>
    public const string RabbitMqImage = "docker.io/library/rabbitmq:4.4";

    /// <summary>
    /// Upper bound for creating and starting each container, including a first-time image pull.
    /// A missing Docker endpoint fails immediately; this only stops an unresponsive engine or a
    /// stalled pull from hanging the run.
    /// </summary>
    public static readonly TimeSpan StartupTimeout = TimeSpan.FromMinutes(3);

    private PostgreSqlContainer? _postgres;
    private RedisContainer? _redis;
    private RabbitMqContainer? _rabbitMq;
    private CotejoApiFactory? _factory;

    public CotejoApiFactory Factory => _factory
        ?? throw new InvalidOperationException("The Api fixture has not been initialized.");

    public async Task InitializeAsync()
    {
        // Start the three containers in parallel; each goes through the guard on its own.
        var postgres = DockerGuard.StartAsync(
            token => StartAsync(
                () => new PostgreSqlBuilder(PostgreSqlImage).WithDatabase(PostgreSqlConnectionName).Build(),
                token),
            StartupTimeout,
            PostgreSqlImage);
        var redis = DockerGuard.StartAsync(
            token => StartAsync(() => new RedisBuilder(RedisImage).Build(), token), StartupTimeout, RedisImage);
        var rabbitMq = DockerGuard.StartAsync(
            token => StartAsync(() => new RabbitMqBuilder(RabbitMqImage).Build(), token), StartupTimeout, RabbitMqImage);

        try
        {
            await Task.WhenAll(postgres, redis, rabbitMq);
        }
        catch
        {
            // xUnit does not call DisposeAsync when InitializeAsync fails: release what did start.
            await DisposeIfStartedAsync(postgres);
            await DisposeIfStartedAsync(redis);
            await DisposeIfStartedAsync(rabbitMq);
            throw;
        }

        _postgres = postgres.Result;
        _redis = redis.Result;
        _rabbitMq = rabbitMq.Result;

        _factory = new CotejoApiFactory(new Dictionary<string, string>
        {
            [PostgreSqlConnectionName] = _postgres.GetConnectionString(),
            [RedisConnectionName] = _redis.GetConnectionString(),
            [RabbitMqConnectionName] = _rabbitMq.GetConnectionString(),
        });
    }

    public async Task DisposeAsync()
    {
        if (_factory is not null)
        {
            await _factory.DisposeAsync();
        }

        foreach (var container in new IAsyncDisposable?[] { _postgres, _redis, _rabbitMq })
        {
            if (container is not null)
            {
                await container.DisposeAsync();
            }
        }
    }

    private static async Task<TContainer> StartAsync<TContainer>(
        Func<TContainer> build, CancellationToken cancellationToken)
        where TContainer : IContainer
    {
        // Build() checks the Docker endpoint, so it runs inside the guard as well.
        var container = build();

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

    private static async Task DisposeIfStartedAsync<TContainer>(Task<TContainer> start)
        where TContainer : IAsyncDisposable
    {
        if (start.IsCompletedSuccessfully)
        {
            await start.Result.DisposeAsync();
        }
    }
}

[CollectionDefinition(Name)]
public sealed class ApiCollection : ICollectionFixture<ApiFixture>
{
    public const string Name = "Api";
}
