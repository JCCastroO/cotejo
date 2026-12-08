using Cotejo.Application.Abstractions.Messaging;
using Cotejo.Data.IntegrationTests.Messaging.Fixtures;
using Cotejo.Data.Messaging;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Storage;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Diagnostics.HealthChecks;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Options;

namespace Cotejo.Data.IntegrationTests;

// Registration only: resolving the DbContext does not open a connection, so these tests need no Docker.
public sealed class DependencyInjectionTests
{
    private const string ConnectionString = "Host=localhost;Port=5432;Database=cotejo;Username=cotejo;Password=not-a-secret";

    private static IHostApplicationBuilder CreateBuilder()
    {
        var builder = Host.CreateEmptyApplicationBuilder(new HostApplicationBuilderSettings());
        builder.Configuration.AddInMemoryCollection(new Dictionary<string, string?>
        {
            [$"ConnectionStrings:{DependencyInjection.ConnectionName}"] = ConnectionString,
        });

        return builder;
    }

    [Fact]
    public void ConnectionName_matches_the_AppHost_database_resource()
    {
        DependencyInjection.ConnectionName.Should().Be("cotejo");
    }

    [Fact]
    public void AddData_registers_CotejoDbContext_bound_to_the_Aspire_connection_string()
    {
        var builder = CreateBuilder();

        var returned = builder.AddData();

        returned.Should().BeSameAs(builder);
        using var provider = builder.Services.BuildServiceProvider();
        using var scope = provider.CreateScope();
        var context = scope.ServiceProvider.GetRequiredService<CotejoDbContext>();
        context.Database.ProviderName.Should().Be("Npgsql.EntityFrameworkCore.PostgreSQL");
        context.Database.GetConnectionString().Should().Be(ConnectionString);
    }

    [Fact]
    public void AddData_keeps_the_migrations_history_in_schema_messaging_and_the_Aspire_retries()
    {
        var builder = CreateBuilder();

        builder.AddData();

        using var provider = builder.Services.BuildServiceProvider();
        using var scope = provider.CreateScope();
        var context = scope.ServiceProvider.GetRequiredService<CotejoDbContext>();
        var relational = RelationalOptionsExtension.Extract(context.GetService<IDbContextOptions>());
        relational.MigrationsHistoryTableSchema.Should().Be(CotejoDbContextOptions.MigrationsHistorySchema);
        relational.MigrationsHistoryTableName.Should().Be(CotejoDbContextOptions.MigrationsHistoryTable);
        context.Database.GetConnectionString().Should().Be(ConnectionString);
        context.Database.CreateExecutionStrategy().RetriesOnFailure.Should().BeTrue();
    }

    // Task #71, ADR-0010 section 10 (O6/O7): EF Core must not put parameter values or detailed data into
    // exceptions, logs or traces. Both switches stay off outside Development (EF default, asserted here).
    [Theory]
    [InlineData("Production")]
    [InlineData("Staging")]
    public void AddData_never_enables_sensitive_data_logging_or_detailed_errors_outside_Development(string environmentName)
    {
        var builder = Host.CreateEmptyApplicationBuilder(new HostApplicationBuilderSettings { EnvironmentName = environmentName });
        builder.Configuration.AddInMemoryCollection(new Dictionary<string, string?>
        {
            [$"ConnectionStrings:{DependencyInjection.ConnectionName}"] = ConnectionString,
        });

        builder.AddData();

        builder.Environment.IsDevelopment().Should().BeFalse();
        using var provider = builder.Services.BuildServiceProvider();
        using var scope = provider.CreateScope();
        var context = scope.ServiceProvider.GetRequiredService<CotejoDbContext>();
        var core = context.GetService<IDbContextOptions>().FindExtension<CoreOptionsExtension>();
        core.Should().NotBeNull();
        core!.IsSensitiveDataLoggingEnabled.Should().BeFalse();
        core.DetailedErrorsEnabled.Should().BeFalse();
    }

    [Fact]
    public void AddData_keeps_the_integration_health_check()
    {
        var builder = CreateBuilder();

        builder.AddData();

        using var provider = builder.Services.BuildServiceProvider();
        var options = provider.GetRequiredService<IOptions<HealthCheckServiceOptions>>().Value;
        options.Registrations.Select(registration => registration.Name).Should().Contain(nameof(CotejoDbContext));
    }

    [Fact]
    public void AddData_registers_OutboxWriter_as_the_scoped_IOutbox()
    {
        var builder = CreateBuilder();

        builder.AddData();

        var descriptor = builder.Services.Should().ContainSingle(d => d.ServiceType == typeof(IOutbox)).Subject;
        descriptor.Lifetime.Should().Be(ServiceLifetime.Scoped);
        descriptor.ImplementationType.Should().Be<OutboxWriter>();
        using var provider = builder.Services.BuildServiceProvider(
            new ServiceProviderOptions { ValidateScopes = true, ValidateOnBuild = true });
        using var scope = provider.CreateScope();
        var outbox = scope.ServiceProvider.GetRequiredService<IOutbox>();
        outbox.Should().BeOfType<OutboxWriter>();
        scope.ServiceProvider.GetRequiredService<IOutbox>().Should().BeSameAs(outbox);
    }

    [Fact]
    public void AddData_shares_the_single_integration_event_registry_and_adds_the_system_clock()
    {
        var builder = CreateBuilder();

        builder.AddData();
        builder.Services.AddIntegrationEventRegistry();

        builder.Services.Count(d => d.ServiceType == typeof(IntegrationEventRegistry)).Should().Be(1);
        using var provider = builder.Services.BuildServiceProvider();
        provider.GetRequiredService<TimeProvider>().Should().BeSameAs(TimeProvider.System);
    }

    [Fact]
    public void AddData_registers_PostgresOutboxRelay_as_the_singleton_IOutboxRelay_with_a_default_batch_of_20()
    {
        var builder = CreateBuilder();

        builder.AddData();

        var descriptor = builder.Services.Should().ContainSingle(d => d.ServiceType == typeof(IOutboxRelay)).Subject;
        descriptor.Lifetime.Should().Be(ServiceLifetime.Singleton);
        descriptor.ImplementationType.Should().Be<PostgresOutboxRelay>();
        using var provider = builder.Services.BuildServiceProvider(
            new ServiceProviderOptions { ValidateScopes = true, ValidateOnBuild = true });
        provider.GetRequiredService<IOutboxRelay>().Should().BeOfType<PostgresOutboxRelay>();
        provider.GetRequiredService<IOptions<OutboxRelayOptions>>().Value.BatchSize.Should().Be(20);
    }

    [Fact]
    public void AddData_binds_the_relay_batch_size_from_Outbox_Relay()
    {
        var builder = CreateBuilder();
        builder.Configuration.AddInMemoryCollection(new Dictionary<string, string?> { ["Outbox:Relay:BatchSize"] = "7" });

        builder.AddData();

        using var provider = builder.Services.BuildServiceProvider();
        provider.GetRequiredService<IOptions<OutboxRelayOptions>>().Value.BatchSize.Should().Be(7);
    }

    [Theory]
    [InlineData("0")]
    [InlineData("-1")]
    public void AddData_rejects_a_relay_batch_size_that_is_not_positive(string batchSize)
    {
        var builder = CreateBuilder();
        builder.Configuration.AddInMemoryCollection(new Dictionary<string, string?> { ["Outbox:Relay:BatchSize"] = batchSize });

        builder.AddData();

        using var provider = builder.Services.BuildServiceProvider();
        var act = () => provider.GetRequiredService<IOptions<OutboxRelayOptions>>().Value;
        act.Should().Throw<OptionsValidationException>().WithMessage("*BatchSize must be positive*");
    }

    [Fact]
    public void AddData_binds_the_relay_retry_settings_from_Outbox_Relay()
    {
        var builder = CreateBuilder();
        builder.Configuration.AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["Outbox:Relay:MaxAttempts"] = "4",
            ["Outbox:Relay:BaseRetryDelay"] = "00:00:02",
            ["Outbox:Relay:MaxRetryDelay"] = "00:01:00",
        });

        builder.AddData();

        using var provider = builder.Services.BuildServiceProvider();
        var options = provider.GetRequiredService<IOptions<OutboxRelayOptions>>().Value;
        options.MaxAttempts.Should().Be(4);
        options.BaseRetryDelay.Should().Be(TimeSpan.FromSeconds(2));
        options.MaxRetryDelay.Should().Be(TimeSpan.FromMinutes(1));
    }

    [Theory]
    [InlineData("Outbox:Relay:MaxAttempts", "0", "*MaxAttempts must be positive*")]
    [InlineData("Outbox:Relay:BaseRetryDelay", "00:00:00", "*BaseRetryDelay must be positive*")]
    [InlineData("Outbox:Relay:MaxRetryDelay", "00:00:01", "*MaxRetryDelay must not be less than*BaseRetryDelay*")]
    public void AddData_rejects_invalid_relay_retry_settings(string key, string value, string expectedMessage)
    {
        var builder = CreateBuilder();
        builder.Configuration.AddInMemoryCollection(new Dictionary<string, string?> { [key] = value });

        builder.AddData();

        using var provider = builder.Services.BuildServiceProvider();
        var act = () => provider.GetRequiredService<IOptions<OutboxRelayOptions>>().Value;
        act.Should().Throw<OptionsValidationException>().WithMessage(expectedMessage);
    }

    [Fact]
    public void AddData_keeps_pooling_with_the_tenant_bound_wrapper_and_the_single_public_constructor()
    {
        var builder = CreateBuilder();

        builder.AddData();

        using var provider = builder.Services.BuildServiceProvider(
            new ServiceProviderOptions { ValidateScopes = true, ValidateOnBuild = true });
        CotejoDbContext first;
        using (var scope = provider.CreateScope())
        {
            first = scope.ServiceProvider.GetRequiredService<CotejoDbContext>();
        }

        using var next = provider.CreateScope();
        next.ServiceProvider.GetRequiredService<CotejoDbContext>().Should().BeSameAs(first, "the context is pooled");
        builder.Services.Count(d => d.ServiceType == typeof(CotejoDbContext)).Should().Be(1);
        typeof(CotejoDbContext).GetConstructors().Should().ContainSingle()
            .Which.GetParameters().Should().ContainSingle().Which.ParameterType
            .Should().Be<DbContextOptions<CotejoDbContext>>();
    }

    [Fact]
    public void AddData_keeps_a_TimeProvider_registered_before_it()
    {
        var builder = CreateBuilder();
        var clock = new FixedTimeProvider(DateTimeOffset.UnixEpoch);
        builder.Services.AddSingleton<TimeProvider>(clock);

        builder.AddData();

        using var provider = builder.Services.BuildServiceProvider();
        provider.GetRequiredService<TimeProvider>().Should().BeSameAs(clock);
    }
}
