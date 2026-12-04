using Cotejo.Application.Abstractions.Messaging;
using Cotejo.Data.Audit;
using Cotejo.Data.Closing;
using Cotejo.Data.Contracts;
using Cotejo.Data.Ingestion;
using Cotejo.Data.Insights;
using Cotejo.Data.Ledger;
using Cotejo.Data.Messaging;
using Cotejo.Data.Reconciliation;
using Cotejo.Data.Tenancy;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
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
    /// Then calls each module's Data registration (ADR-0006), which adds the module's
    /// <see cref="Application.Modules.ModuleDescriptor"/> to the module catalogue.
    /// Also registers the scoped <see cref="IOutbox"/> (<see cref="OutboxWriter"/>, ADR-0008) on the
    /// scoped context, with the singletons it needs: the shared <see cref="IntegrationEventRegistry"/>
    /// (the same instance <c>AddApplication()</c> uses) and <see cref="TimeProvider.System"/> unless a
    /// <see cref="TimeProvider"/> is already registered.
    /// </summary>
    public static IHostApplicationBuilder AddData(this IHostApplicationBuilder builder)
    {
        ArgumentNullException.ThrowIfNull(builder);

        builder.AddNpgsqlDbContext<CotejoDbContext>(
            ConnectionName,
            configureDbContextOptions: options => options.UseNpgsql(CotejoDbContextOptions.ConfigureNpgsql));

        builder.Services.AddIntegrationEventRegistry();
        builder.Services.TryAddSingleton(TimeProvider.System);
        builder.Services.AddScoped<IOutbox, OutboxWriter>();

        builder.Services
            .AddTenancyData()
            .AddContractsData()
            .AddIngestionData()
            .AddLedgerData()
            .AddReconciliationData()
            .AddClosingData()
            .AddInsightsData()
            .AddAuditData();

        return builder;
    }
}
