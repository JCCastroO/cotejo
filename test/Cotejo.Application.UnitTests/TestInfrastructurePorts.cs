using Cotejo.Application.Abstractions.Messaging;
using Cotejo.Application.Abstractions.Persistence;
using Cotejo.Application.Tenancy;
using Microsoft.Extensions.DependencyInjection;

namespace Cotejo.Application.UnitTests;

public static class TestInfrastructurePortsExtensions
{
    /// <summary>
    /// Registers do-nothing stand-ins for the ports that infrastructure projects implement (outbox, unit of work,
    /// identity provider), so a container built from <c>AddApplication()</c> alone validates.
    /// </summary>
    public static IServiceCollection AddTestInfrastructurePorts(this IServiceCollection services) =>
        services
            .AddScoped(_ => Substitute.For<IOutbox>())
            .AddScoped(_ => Substitute.For<IUnitOfWork>())
            .AddScoped(_ => Substitute.For<ITenantClientManager>());
}
