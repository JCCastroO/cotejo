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
using Microsoft.Extensions.Configuration;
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
    /// Registers the scoped <see cref="IConsumerExecution"/> (<see cref="EfCoreConsumerExecution"/>,
    /// task #32), the consumer idempotency guard the dispatcher resolves in each handler's scope.
    /// Registers the singleton <see cref="IOutboxRelay"/> (<see cref="PostgresOutboxRelay"/>, ADR-0008
    /// section 3) with its <see cref="OutboxRelayOptions"/> bound from <c>Outbox:Relay</c> (batch size and,
    /// task #33, max attempts and retry backoff; task #34, enabled flag and polling interval; invalid values
    /// fail on first use). Nothing calls it here: running it in the background is the job of
    /// <see cref="AddOutboxRelay"/>; tests may call it directly.
    /// The relay uses the shared <see cref="IIntegrationEventDispatcher"/> (the same singleton
    /// <c>AddApplication()</c> registers; added here if missing).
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
        builder.Services.AddScoped<IConsumerExecution, EfCoreConsumerExecution>();

        builder.Services.AddOptions<OutboxRelayOptions>()
            .Bind(builder.Configuration.GetSection(OutboxRelayOptions.SectionName))
            .Validate(
                options => options.BatchSize > 0,
                $"{OutboxRelayOptions.SectionName}:{nameof(OutboxRelayOptions.BatchSize)} must be positive.")
            .Validate(
                options => options.MaxAttempts > 0,
                $"{OutboxRelayOptions.SectionName}:{nameof(OutboxRelayOptions.MaxAttempts)} must be positive.")
            .Validate(
                options => options.BaseRetryDelay > TimeSpan.Zero,
                $"{OutboxRelayOptions.SectionName}:{nameof(OutboxRelayOptions.BaseRetryDelay)} must be positive.")
            .Validate(
                options => options.MaxRetryDelay >= options.BaseRetryDelay,
                $"{OutboxRelayOptions.SectionName}:{nameof(OutboxRelayOptions.MaxRetryDelay)} must not be less than {OutboxRelayOptions.SectionName}:{nameof(OutboxRelayOptions.BaseRetryDelay)}.")
            .Validate(
                options => options.PollingInterval > TimeSpan.Zero,
                $"{OutboxRelayOptions.SectionName}:{nameof(OutboxRelayOptions.PollingInterval)} must be positive.");
        builder.Services.AddIntegrationEventDispatcher();
        builder.Services.TryAddSingleton<IOutboxRelay, PostgresOutboxRelay>();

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

    /// <summary>
    /// Registers <see cref="OutboxRelayHostedService"/>, which runs the <see cref="IOutboxRelay"/> registered by
    /// <see cref="AddData"/> in the background (ADR-0008 section 3, task #34), <b>only when</b>
    /// <c>Outbox:Relay:Enabled</c> is <see langword="true"/>; a missing key means <see langword="false"/> and
    /// nothing is registered. Producers can enqueue either way. The Api calls it once, after <c>AddData()</c>;
    /// calling it again adds nothing. The polling interval is <c>Outbox:Relay:PollingInterval</c>
    /// (<see cref="OutboxRelayOptions.PollingInterval"/>).
    /// </summary>
    public static IHostApplicationBuilder AddOutboxRelay(this IHostApplicationBuilder builder)
    {
        ArgumentNullException.ThrowIfNull(builder);

        var enabled = builder.Configuration
            .GetSection(OutboxRelayOptions.SectionName)
            .GetValue<bool>(nameof(OutboxRelayOptions.Enabled));
        if (enabled)
        {
            builder.Services.TryAddEnumerable(ServiceDescriptor.Singleton<IHostedService, OutboxRelayHostedService>());
        }

        return builder;
    }
}
