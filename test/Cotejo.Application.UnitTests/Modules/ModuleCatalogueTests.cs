using Cotejo.Application.Audit;
using Cotejo.Application.Closing;
using Cotejo.Application.Contracts;
using Cotejo.Application.Ingestion;
using Cotejo.Application.Insights;
using Cotejo.Application.Ledger;
using Cotejo.Application.Modules;
using Cotejo.Application.Reconciliation;
using Cotejo.Application.Tenancy;
using Mediator;
using Microsoft.Extensions.DependencyInjection;

namespace Cotejo.Application.UnitTests.Modules;

public sealed class ModuleCatalogueTests
{
    private static readonly string[] ExpectedModules =
        ["Tenancy", "Contracts", "Ingestion", "Ledger", "Reconciliation", "Closing", "Insights", "Audit"];

    public static TheoryData<string, Func<IServiceCollection, IServiceCollection>> ModuleRegistrations => new()
    {
        { "Tenancy", services => services.AddTenancy() },
        { "Contracts", services => services.AddContracts() },
        { "Ingestion", services => services.AddIngestion() },
        { "Ledger", services => services.AddLedger() },
        { "Reconciliation", services => services.AddReconciliation() },
        { "Closing", services => services.AddClosing() },
        { "Insights", services => services.AddInsights() },
        { "Audit", services => services.AddAudit() },
    };

    [Fact]
    public void AddApplication_registers_exactly_the_eight_modules_in_the_catalogue()
    {
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddTestMetrics();
        services.AddApplication();
        services.AddTestInfrastructurePorts();

        using var provider = services.BuildServiceProvider(new ServiceProviderOptions
        {
            ValidateOnBuild = true,
            ValidateScopes = true,
        });
        var catalogue = provider.GetRequiredService<IEnumerable<ModuleDescriptor>>().ToList();

        catalogue.Select(module => module.Name).Should().BeEquivalentTo(ExpectedModules);
        catalogue.Should().OnlyContain(module => module.Layer == ModuleLayer.Application);
    }

    [Fact]
    public void AddApplication_registers_the_mediator_only_once()
    {
        var services = new ServiceCollection();

        services.AddApplication();
        services.AddTestInfrastructurePorts();

        services.Count(descriptor => descriptor.ServiceType == typeof(IMediator)).Should().Be(1);
    }

    [Theory]
    [MemberData(nameof(ModuleRegistrations))]
    public void Module_registration_adds_its_descriptor_once(
        string module,
        Func<IServiceCollection, IServiceCollection> register)
    {
        var services = new ServiceCollection();

        var returned = register(services);

        returned.Should().BeSameAs(services);
        var registration = services.Where(descriptor => descriptor.ServiceType == typeof(ModuleDescriptor))
            .Should().ContainSingle().Subject;
        registration.ServiceType.Should().Be<ModuleDescriptor>();
        registration.Lifetime.Should().Be(ServiceLifetime.Singleton);
        registration.ImplementationInstance.Should().Be(new ModuleDescriptor(module, ModuleLayer.Application));
    }
}
