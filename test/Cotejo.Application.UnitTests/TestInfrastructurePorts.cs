using Cotejo.Application.Tenancy;
using Microsoft.Extensions.DependencyInjection;

namespace Cotejo.Application.UnitTests;

public static class TestInfrastructurePortsExtensions
{
    /// <summary>
    /// Registers a do-nothing stand-in for the port that an infrastructure project implements (the identity
    /// provider), so a container built from <c>AddApplication()</c> alone validates.
    /// </summary>
    public static IServiceCollection AddTestInfrastructurePorts(this IServiceCollection services) =>
        services.AddScoped(_ => Substitute.For<ITenantClientManager>());
}
