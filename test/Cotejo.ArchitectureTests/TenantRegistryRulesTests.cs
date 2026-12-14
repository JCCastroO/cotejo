using System.Reflection;
using Cotejo.Application.Tenancy;
using Cotejo.ArchitectureTests.Fixtures.ForbiddenTenantListing.Outside;
using Cotejo.ArchitectureTests.Rules;
using Cotejo.Domain.Abstractions;
using Cotejo.Domain.Tenancy;

namespace Cotejo.ArchitectureTests;

/// <summary>
/// Issue #139, ADR-0014 section 3: <c>Tenant</c> is the registry of tenants, so it is not <c>ITenantOwned</c>, and the
/// repository methods that list or search tenants are called only from <c>...Tenancy.Platform</c>.
/// </summary>
public class TenantRegistryRulesTests
{
    private const string PlatformNamespace = "Cotejo.Application.Tenancy.Platform";

    private const string FixtureNamespace = "Cotejo.ArchitectureTests.Fixtures.ForbiddenTenantListing";

    private static readonly string[] CrossTenantMethods =
    [nameof(ITenantRepository.ListAsync), nameof(ITenantRepository.CountAsync), nameof(ITenantRepository.FindByCnpjAsync)];

    private static readonly string[] TenantSafeMethods =
    [
        nameof(ITenantRepository.Add),
        nameof(ITenantRepository.GetByIdAsync),
        nameof(ITenantRepository.Remove),
        nameof(ITenantRepository.SaveChangesAsync),
    ];

    private static readonly string[] InspectedProjects =
    [
        LayerGraph.Domain,
        LayerGraph.Application,
        LayerGraph.Data,
        LayerGraph.Cache,
        LayerGraph.Transport,
        LayerGraph.Identity,
        LayerGraph.ServiceDefaults,
        LayerGraph.Api,
    ];

    public static TheoryData<string> InspectedSourceProjects => new(InspectedProjects);

    [Fact]
    public void Tenant_is_not_ITenantOwned() =>
        typeof(ITenantOwned).IsAssignableFrom(typeof(Tenant)).Should().BeFalse();

    [Fact]
    public void OnboardingRequest_is_not_ITenantOwned() =>
        typeof(ITenantOwned).IsAssignableFrom(typeof(OnboardingRequest)).Should().BeFalse(
            "the onboarding request is platform-level, like Tenant (ADR-0014 section 3); its TenantId is the tenant being created");

    [Fact]
    public void Tenant_has_no_TenantId_member() =>
        typeof(Tenant).GetProperty("TenantId").Should().BeNull();

    [Fact]
    public void Inspected_projects_are_every_source_project_except_AppHost() =>
        InspectedProjects.Should().BeEquivalentTo(
            RepositoryLayout.SourceProjects.Keys.Where(name => name != LayerGraph.AppHost),
            "a new src/ project must be added to the tenant listing rule (AppHost is not referenced)");

    [Fact]
    public void Every_repository_method_is_either_tenant_safe_or_in_the_platform_only_list()
    {
        var declared = typeof(ITenantRepository).GetMethods().Select(method => method.Name).ToList();

        declared.Should().BeEquivalentTo(
            [.. TenantSafeMethods, .. CrossTenantMethods],
            "a method that lists or searches tenants must be added to CrossTenantMethods so only Tenancy.Platform can call it");
    }

    [Theory]
    [MemberData(nameof(InspectedSourceProjects))]
    public void Only_Tenancy_Platform_calls_the_list_and_search_methods(string project) =>
        TypeDependencyRules.ShouldCallOnlyFromNamespace(
            Assembly.Load(new AssemblyName(project)),
            typeof(ITenantRepository),
            CrossTenantMethods,
            PlatformNamespace);

    [Fact]
    public void Rule_fails_on_a_type_outside_Platform_calling_list_or_search()
    {
        var act = () => TypeDependencyRules.ShouldCallOnlyFromNamespace(
            typeof(TenantFacingHandlerListingTenants).Assembly,
            typeof(ITenantRepository),
            CrossTenantMethods,
            $"{FixtureNamespace}.Platform",
            FixtureNamespace);

        act.Should().Throw<Exception>().Which.Message
            .Should().Contain(nameof(TenantFacingHandlerListingTenants))
            .And.Contain(nameof(ITenantRepository.ListAsync))
            .And.Contain(nameof(ITenantRepository.FindByCnpjAsync))
            .And.NotContain(nameof(TenantFacingHandlerReadingItsOwnRow))
            .And.NotContain("PlatformHandlerListingTenants", "the allowed namespace may call them");
    }
}
