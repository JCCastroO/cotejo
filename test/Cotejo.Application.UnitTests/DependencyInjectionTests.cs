using Mediator;
using Microsoft.Extensions.DependencyInjection;

namespace Cotejo.Application.UnitTests;

public class DependencyInjectionTests
{
    private static ServiceProvider BuildProvider()
    {
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddTestMetrics();
        services.AddApplication();
        services.AddTestInfrastructurePorts();

        return services.BuildServiceProvider(new ServiceProviderOptions
        {
            ValidateOnBuild = true,
            ValidateScopes = true,
        });
    }

    [Fact]
    public void AddApplication_BuildsWithValidation()
    {
        using var provider = BuildProvider();

        Assert.NotNull(provider);
    }

    [Fact]
    public void AddApplication_RegistersSender()
    {
        using var provider = BuildProvider();
        using var scope = provider.CreateScope();

        var sender = scope.ServiceProvider.GetRequiredService<ISender>();

        Assert.NotNull(sender);
    }

    [Fact]
    public void AddApplication_RegistersPublisherAndMediator()
    {
        using var provider = BuildProvider();
        using var scope = provider.CreateScope();

        Assert.NotNull(scope.ServiceProvider.GetRequiredService<IPublisher>());
        Assert.NotNull(scope.ServiceProvider.GetRequiredService<IMediator>());
    }
}
