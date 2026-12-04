using Cotejo.Data.Messaging;
using Npgsql.EntityFrameworkCore.PostgreSQL.Infrastructure;

namespace Cotejo.Data;

/// <summary>
/// Npgsql provider options shared by every place that builds <see cref="CotejoDbContext"/> options:
/// <see cref="DependencyInjection.AddData"/>, <see cref="CotejoDesignTimeDbContextFactory"/> and tests.
/// </summary>
public static class CotejoDbContextOptions
{
    /// <summary>The EF Core default history table name.</summary>
    public const string MigrationsHistoryTable = "__EFMigrationsHistory";

    /// <summary>The single migrations history lives in schema <c>messaging</c> (task #28).</summary>
    public const string MigrationsHistorySchema = MessagingSchema.Name;

    /// <summary>Applies the Cotejo provider options, e.g. <c>UseNpgsql(connectionString, ConfigureNpgsql)</c>.</summary>
    public static void ConfigureNpgsql(NpgsqlDbContextOptionsBuilder npgsql)
    {
        ArgumentNullException.ThrowIfNull(npgsql);

        npgsql.MigrationsHistoryTable(MigrationsHistoryTable, MigrationsHistorySchema);
    }
}
