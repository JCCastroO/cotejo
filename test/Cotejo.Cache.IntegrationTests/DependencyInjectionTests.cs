using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Diagnostics.HealthChecks;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Options;
using StackExchange.Redis;

namespace Cotejo.Cache.IntegrationTests;

// Registration only: resolving IConnectionMultiplexer would connect to Redis, so these tests inspect
// the service descriptors and options instead and need no Docker.
public sealed class DependencyInjectionTests
{
    private const string ConnectionString = "localhost:6380,password=not-a-secret";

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
    public void ConnectionName_matches_the_AppHost_redis_resource()
    {
        DependencyInjection.ConnectionName.Should().Be("cache");
    }

    [Fact]
    public void AddCache_registers_a_singleton_IConnectionMultiplexer_bound_to_the_Aspire_connection_string()
    {
        var builder = CreateBuilder();

        var returned = builder.AddCache();

        returned.Should().BeSameAs(builder);
        builder.Services.Should().ContainSingle(descriptor =>
            descriptor.ServiceType == typeof(IConnectionMultiplexer) && !descriptor.IsKeyedService)
            .Which.Lifetime.Should().Be(ServiceLifetime.Singleton);

        using var provider = builder.Services.BuildServiceProvider();
        var options = provider.GetRequiredService<IOptionsMonitor<ConfigurationOptions>>().Get(Options.DefaultName);
        options.EndPoints.Select(endPoint => endPoint.ToString()).Should().ContainSingle()
            .Which.Should().EndWith(":6380");
        options.Password.Should().Be("not-a-secret");
    }

    [Fact]
    public void AddCache_keeps_the_integration_health_check()
    {
        var builder = CreateBuilder();

        builder.AddCache();

        using var provider = builder.Services.BuildServiceProvider();
        var options = provider.GetRequiredService<IOptions<HealthCheckServiceOptions>>().Value;
        options.Registrations.Select(registration => registration.Name).Should().Contain("StackExchange.Redis");
    }
}
