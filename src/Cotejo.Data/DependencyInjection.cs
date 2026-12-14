using Cotejo.Application.Abstractions.Messaging;
using Cotejo.Application.Abstractions.Persistence;
using Cotejo.Data.Audit;
using Cotejo.Data.Closing;
using Cotejo.Data.Contracts;
using Cotejo.Data.Ingestion;
using Cotejo.Data.Insights;
using Cotejo.Data.Ledger;
using Cotejo.Data.Messaging;
using Cotejo.Data.MultiTenancy;
using Cotejo.Data.Reconciliation;
using Cotejo.Data.Seeding;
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
    /// The relay also needs the singleton <see cref="OutboxMetrics"/> (registered here), which builds its meter
    /// from the <see cref="System.Diagnostics.Metrics.IMeterFactory"/> the host provides (<c>AddMetrics()</c>, as
    /// for <c>ApplicationMetrics</c>, ADR-0010 section 6).
    /// The relay uses the shared <see cref="IIntegrationEventDispatcher"/> (the same singleton
    /// <c>AddApplication()</c> registers; added here if missing).
    /// </summary>
    public static IHostApplicationBuilder AddData(this IHostApplicationBuilder builder)
    {
        ArgumentNullException.ThrowIfNull(builder);

        builder.AddNpgsqlDbContext<CotejoDbContext>(
            ConnectionName,
            configureDbContextOptions: options => options.UseNpgsql(CotejoDbContextOptions.ConfigureNpgsql));

        builder.Services.AddTenantBoundDbContext<CotejoDbContext>();

        builder.Services.AddIntegrationEventRegistry();
        builder.Services.TryAddSingleton(TimeProvider.System);
        builder.Services.AddScoped<IOutbox, OutboxWriter>();
        builder.Services.AddScoped<IConsumerExecution, EfCoreConsumerExecution>();
        builder.Services.AddScoped<IUnitOfWork, EfCoreUnitOfWork>();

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
        builder.Services.TryAddSingleton<OutboxMetrics>();
        builder.Services.TryAddSingleton<IOutboxRelay, PostgresOutboxRelay>();

        // Development seeders (task #56); each module's Add<Module>Data() adds its own the same way.
        builder.Services.TryAddEnumerable(ServiceDescriptor.Singleton<IDevelopmentSeeder, MessagingDevelopmentSeeder>());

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

    /// <summary>
    /// Applies the <see cref="CotejoDbContext"/> migrations at startup (ADR-0008 section 9, task #55),
    /// <b>only when both</b> <c>Database:MigrateOnStartup</c> is <see langword="true"/> and the host environment is
    /// Development; otherwise it does nothing (a missing key means <see langword="false"/>, and the environment
    /// check wins over the flag). It runs <see cref="CotejoMigrations.MigrateCotejoDatabaseAsync"/> (session
    /// advisory lock) inside <c>CreateExecutionStrategy()</c>, in a DI scope of its own, and never calls
    /// <c>Database.MigrateAsync()</c> directly. The Api calls it after <c>Build()</c> and before <c>Run()</c>, so
    /// before the outbox relay hosted service starts. The database must already exist.
    /// After a successful migration it also runs every registered development seeder (task #56), but only
    /// when <c>Database:SeedOnStartup</c> is <see langword="true"/> too (a missing key means <see langword="false"/>);
    /// nothing is seeded when the migration throws.
    /// </summary>
    public static async Task ApplyCotejoMigrationsAsync(this IHost host, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(host);

        var environment = host.Services.GetRequiredService<IHostEnvironment>();
        var configuration = host.Services.GetRequiredService<IConfiguration>();
        if (!environment.IsDevelopment() || !configuration.GetValue<bool>(MigrateOnStartupKey))
        {
            return;
        }

        var scope = host.Services.CreateAsyncScope();
        await using (scope.ConfigureAwait(false))
        {
            var context = scope.ServiceProvider.GetRequiredService<CotejoDbContext>();
            await context.Database.CreateExecutionStrategy()
                .ExecuteAsync(ct => context.Database.MigrateCotejoDatabaseAsync(ct), cancellationToken)
                .ConfigureAwait(false);

            if (configuration.GetValue<bool>(SeedOnStartupKey))
            {
                await DevelopmentSeedRunner.RunAsync(
                    context,
                    scope.ServiceProvider.GetServices<IDevelopmentSeeder>(),
                    cancellationToken).ConfigureAwait(false);
            }
        }
    }

    private const string MigrateOnStartupKey = "Database:MigrateOnStartup";
    private const string SeedOnStartupKey = "Database:SeedOnStartup";
}
