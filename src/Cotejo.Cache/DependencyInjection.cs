using Microsoft.Extensions.Hosting;

namespace Cotejo.Cache;

/// <summary>
/// Registers the Cache layer services. The Api composes it via <c>builder.AddCache()</c>.
/// </summary>
public static class DependencyInjection
{
    /// <summary>
    /// Connection-string name injected by the AppHost for the <c>cache</c> Redis resource
    /// (<c>ConnectionStrings:cache</c>).
    /// </summary>
    public const string ConnectionName = "cache";

    /// <summary>
    /// Registers a singleton <c>IConnectionMultiplexer</c> through the Aspire StackExchange.Redis client
    /// integration, which reads <c>ConnectionStrings:cache</c> and adds the health check, tracing and
    /// metrics with their defaults.
    /// </summary>
    public static IHostApplicationBuilder AddCache(this IHostApplicationBuilder builder)
    {
        ArgumentNullException.ThrowIfNull(builder);

        builder.AddRedisClient(ConnectionName);

        return builder;
    }
}
