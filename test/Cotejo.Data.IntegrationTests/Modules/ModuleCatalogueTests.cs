using Cotejo.Application.Modules;
using Cotejo.Data.Audit;
using Cotejo.Data.Closing;
using Cotejo.Data.Contracts;
using Cotejo.Data.Ingestion;
using Cotejo.Data.Insights;
using Cotejo.Data.Ledger;
using Cotejo.Data.Reconciliation;
using Cotejo.Data.Tenancy;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;

namespace Cotejo.Data.IntegrationTests.Modules;

// Registration only: nothing here opens a database connection, so these tests need no Docker.
public sealed class ModuleCatalogueTests
{
    private static readonly string[] ExpectedModules =
        ["Tenancy", "Contracts", "Ingestion", "Ledger", "Reconciliation", "Closing", "Insights", "Audit"];

    public static TheoryData<string, Func<IServiceCollection, IServiceCollection>> ModuleRegistrations => new()
    {
        { "Tenancy", services => services.AddTenancyData() },
        { "Contracts", services => services.AddContractsData() },
        { "Ingestion", services => services.AddIngestionData() },
        { "Ledger", services => services.AddLedgerData() },
        { "Reconciliation", services => services.AddReconciliationData() },
        { "Closing", services => services.AddClosingData() },
        { "Insights", services => services.AddInsightsData() },
        { "Audit", services => services.AddAuditData() },
    };

    [Fact]
    public void AddData_registers_exactly_the_eight_modules_in_the_catalogue()
    {
        var builder = Host.CreateEmptyApplicationBuilder(new HostApplicationBuilderSettings());
        builder.Configuration.AddInMemoryCollection(new Dictionary<string, string?>
        {
            [$"ConnectionStrings:{DependencyInjection.ConnectionName}"] =
                "Host=localhost;Port=5432;Database=cotejo;Username=cotejo;Password=not-a-secret",
        });

        builder.AddData();

        using var provider = builder.Services.BuildServiceProvider();
        var catalogue = provider.GetRequiredService<IEnumerable<ModuleDescriptor>>().ToList();

        catalogue.Select(module => module.Name).Should().BeEquivalentTo(ExpectedModules);
        catalogue.Should().OnlyContain(module => module.Layer == ModuleLayer.Data);
    }

    [Theory]
    [MemberData(nameof(ModuleRegistrations))]
    public void Module_data_registration_adds_its_descriptor_and_only_its_own_services(
        string module,
        Func<IServiceCollection, IServiceCollection> register)
    {
        var services = new ServiceCollection();

        var returned = register(services);

        returned.Should().BeSameAs(services);
        var registration = services.Should().ContainSingle(d => d.ServiceType == typeof(ModuleDescriptor)).Subject;
        // Tenancy also registers its repositories and its Development seeder (task #139); Audit its repository (task #134).
        services.Where(d => d.ServiceType != typeof(ModuleDescriptor)).Select(d => d.ServiceType.Name)
            .Should().BeEquivalentTo(module switch
            {
                "Tenancy" => ["ITenantRepository", "IOnboardingRequestRepository", "IDevelopmentSeeder"],
                "Audit" => ["IAuditEntryRepository"],
                _ => Array.Empty<string>(),
            });
        registration.Lifetime.Should().Be(ServiceLifetime.Singleton);
        registration.ImplementationInstance.Should().Be(new ModuleDescriptor(module, ModuleLayer.Data));
    }
}
