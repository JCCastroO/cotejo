using Cotejo.Application.Abstractions.Messaging;
using Cotejo.Application.Abstractions.Persistence;
using Cotejo.Application.Audit;
using Cotejo.Application.Tenancy;
using Cotejo.Application.Tenancy.Onboarding;
using Microsoft.Extensions.DependencyInjection;

namespace Cotejo.Application.UnitTests;

public static class TestInfrastructurePortsExtensions
{
    /// <summary>
    /// Registers do-nothing stand-ins for the ports that infrastructure projects implement (the identity provider, the
    /// outbox and the unit of work), so a container built from <c>AddApplication()</c> alone validates.
    /// </summary>
    public static IServiceCollection AddTestInfrastructurePorts(this IServiceCollection services) =>
        services
            .AddScoped(_ => Substitute.For<ITenantClientManager>())
            .AddScoped(_ => Substitute.For<ITenantRepository>())
            .AddScoped(_ => Substitute.For<IOnboardingRequestRepository>())
            .AddScoped(_ => Substitute.For<IAuditEntryRepository>())
            .AddScoped(_ => Substitute.For<ITenantAdminProvisioner>())
            .AddScoped(_ => Substitute.For<IOutbox>())
            .AddScoped(_ => Substitute.For<IUnitOfWork>());
}
