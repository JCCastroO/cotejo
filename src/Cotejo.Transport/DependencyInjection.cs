using Microsoft.Extensions.Hosting;

namespace Cotejo.Transport;

/// <summary>
/// Registers the Transport layer services. The Api composes it via <c>builder.AddTransport()</c>.
/// </summary>
public static class DependencyInjection
{
    /// <summary>
    /// Connection-string name injected by the AppHost for the <c>messaging</c> RabbitMQ resource
    /// (<c>ConnectionStrings:messaging</c>).
    /// </summary>
    public const string ConnectionName = "messaging";

    /// <summary>
    /// Registers a singleton RabbitMQ <c>IConnection</c> through the Aspire RabbitMQ client integration,
    /// which reads <c>ConnectionStrings:messaging</c> and adds the health check and tracing with their
    /// defaults.
    /// </summary>
    public static IHostApplicationBuilder AddTransport(this IHostApplicationBuilder builder)
    {
        ArgumentNullException.ThrowIfNull(builder);

        builder.AddRabbitMQClient(ConnectionName);

        return builder;
    }
}
