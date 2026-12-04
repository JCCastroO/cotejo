using Microsoft.Extensions.Hosting;

namespace Cotejo.Data;

/// <summary>
/// Registers the Data layer services. The Api composes it via <c>builder.AddData()</c>.
/// </summary>
public static class DependencyInjection
{
    /// <summary>
    /// Connection-string name injected by the AppHost for the <c>cotejo</c> PostgreSQL database
    /// resource (<c>ConnectionStrings:cotejo</c>).
    /// </summary>
    public const string ConnectionName = "cotejo";

    /// <summary>
    /// Registers <see cref="CotejoDbContext"/> through the Aspire Npgsql EF Core client integration,
    /// which reads <c>ConnectionStrings:cotejo</c> and adds pooling, retries, the health check,
    /// tracing and metrics with their defaults.
    /// </summary>
    public static IHostApplicationBuilder AddData(this IHostApplicationBuilder builder)
    {
        ArgumentNullException.ThrowIfNull(builder);

        builder.AddNpgsqlDbContext<CotejoDbContext>(ConnectionName);

        return builder;
    }
}
