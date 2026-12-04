using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Diagnostics.HealthChecks;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Options;
using RabbitMQ.Client;

namespace Cotejo.Transport.IntegrationTests;

// Registration only: resolving IConnection would connect to RabbitMQ, so these tests inspect the
// service descriptors and the connection factory instead and need no Docker.
public sealed class DependencyInjectionTests
{
    private const string ConnectionString = "amqp://cotejo:not-a-secret@localhost:5673";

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
    public void ConnectionName_matches_the_AppHost_rabbitmq_resource()
    {
        DependencyInjection.ConnectionName.Should().Be("messaging");
    }

    [Fact]
    public void AddTransport_registers_a_singleton_IConnection_bound_to_the_Aspire_connection_string()
    {
        var builder = CreateBuilder();

        var returned = builder.AddTransport();

        returned.Should().BeSameAs(builder);
        builder.Services.Should().ContainSingle(descriptor =>
            descriptor.ServiceType == typeof(IConnection) && !descriptor.IsKeyedService)
            .Which.Lifetime.Should().Be(ServiceLifetime.Singleton);

        using var provider = builder.Services.BuildServiceProvider();
        var factory = provider.GetRequiredService<IConnectionFactory>().Should().BeOfType<ConnectionFactory>().Subject;
        factory.HostName.Should().Be("localhost");
        factory.Port.Should().Be(5673);
        factory.UserName.Should().Be("cotejo");
        factory.Password.Should().Be("not-a-secret");
    }

    [Fact]
    public void AddTransport_keeps_the_integration_health_check()
    {
        var builder = CreateBuilder();

        builder.AddTransport();

        using var provider = builder.Services.BuildServiceProvider();
        var options = provider.GetRequiredService<IOptions<HealthCheckServiceOptions>>().Value;
        options.Registrations.Select(registration => registration.Name).Should().Contain("RabbitMQ.Client");
    }
}
