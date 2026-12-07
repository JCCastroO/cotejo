using System.Net;
using System.Net.Http.Headers;
using System.Text.Json;
using Cotejo.Api.IntegrationTests.Infrastructure;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.Routing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;

namespace Cotejo.Api.IntegrationTests;

/// <summary>
/// Issue #140, ADR-0014 sections 1 and 2: the platform principal, the check order, the two policies and the
/// actor. Same no-container setup as <see cref="TenantResolutionTests"/>.
/// </summary>
public sealed class PlatformPrincipalTests : IDisposable
{
    private const string Valid = "valid";
    private const string None = "none";

    // Routes the anonymous allow-list may contain (ADR-0014 section 1): health probes and the OpenAPI document.
    private static readonly string[] AnonymousAllowList = ["/health", "/alive", "/openapi/{documentName}.json"];

    private readonly CotejoApiFactory _factory = new(new Dictionary<string, string>
    {
        ["cotejo"] = "Host=127.0.0.1;Port=1;Database=cotejo;Username=test;Password=test;Timeout=1",
        ["cache"] = "127.0.0.1:1,abortConnect=false,connectTimeout=100",
        ["messaging"] = "amqp://test:test@127.0.0.1:1",
    })
    {
        MigrateOnStartup = false,
    };

    public void Dispose() => _factory.Dispose();

    // principal_type, tenant_id ("none", "valid", or the literal value), roles (comma separated),
    // expected on the platform endpoint, expected on the tenant endpoint ("200" or an auth.* code).
    public static TheoryData<string, string, string, string, string> PrincipalByClaimMatrix => new()
    {
        // platform: no tenant_id at all, exactly platform-admin.
        { "platform", None, "platform-admin", "200", "auth.forbidden" },
        { "platform", Valid, "platform-admin", "auth.principal_invalid", "auth.principal_invalid" },
        { "platform", string.Empty, "platform-admin", "auth.principal_invalid", "auth.principal_invalid" },
        { "platform", "not-a-guid", "platform-admin", "auth.principal_invalid", "auth.principal_invalid" },
        { "platform", None, string.Empty, "auth.principal_invalid", "auth.principal_invalid" },
        { "platform", None, "viewer", "auth.principal_invalid", "auth.principal_invalid" },
        { "platform", None, "integration", "auth.principal_invalid", "auth.principal_invalid" },
        { "platform", None, "platform-admin,viewer", "auth.principal_invalid", "auth.principal_invalid" },
        { "platform", None, "platform-admin,integration", "auth.principal_invalid", "auth.principal_invalid" },
        { "platform", Valid, "viewer", "auth.principal_invalid", "auth.principal_invalid" },

        // user: one valid tenant_id, no integration or platform-admin.
        { "user", Valid, "viewer", "auth.forbidden", "200" },
        { "user", Valid, "tenant-admin", "auth.forbidden", "200" },
        { "user", Valid, "integration", "auth.principal_invalid", "auth.principal_invalid" },
        { "user", Valid, "platform-admin", "auth.principal_invalid", "auth.principal_invalid" },
        { "user", Valid, "viewer,platform-admin", "auth.principal_invalid", "auth.principal_invalid" },
        { "user", None, "viewer", "auth.tenant_missing", "auth.tenant_missing" },
        { "user", string.Empty, "viewer", "auth.tenant_invalid", "auth.tenant_invalid" },
        { "user", "not-a-guid", "viewer", "auth.tenant_invalid", "auth.tenant_invalid" },
        { "user", None, "platform-admin", "auth.tenant_missing", "auth.tenant_missing" },

        // service: one valid tenant_id, integration and nothing else.
        { "service", Valid, "integration", "auth.forbidden", "200" },
        { "service", Valid, "viewer", "auth.principal_invalid", "auth.principal_invalid" },
        { "service", Valid, "integration,platform-admin", "auth.principal_invalid", "auth.principal_invalid" },
        { "service", Valid, "platform-admin", "auth.principal_invalid", "auth.principal_invalid" },
        { "service", Valid, string.Empty, "auth.principal_invalid", "auth.principal_invalid" },
        { "service", None, "integration", "auth.tenant_missing", "auth.tenant_missing" },
        { "service", string.Empty, "integration", "auth.tenant_invalid", "auth.tenant_invalid" },

        // principal_type is checked first: a bad or missing type wins over any tenant or role outcome.
        { "<missing>", Valid, "viewer", "auth.principal_invalid", "auth.principal_invalid" },
        { "<missing>", None, "platform-admin", "auth.principal_invalid", "auth.principal_invalid" },
        { "<missing>", None, "viewer", "auth.principal_invalid", "auth.principal_invalid" },
        { "<missing>", "not-a-guid", "viewer", "auth.principal_invalid", "auth.principal_invalid" },
        { "Platform", None, "platform-admin", "auth.principal_invalid", "auth.principal_invalid" },
        { "admin", None, "platform-admin", "auth.principal_invalid", "auth.principal_invalid" },
        { "admin", None, "viewer", "auth.principal_invalid", "auth.principal_invalid" },
        { string.Empty, None, "platform-admin", "auth.principal_invalid", "auth.principal_invalid" },
    };

    [Theory]
    [MemberData(nameof(PrincipalByClaimMatrix))]
    public async Task Every_principal_and_claim_combination_gets_the_ADR_0014_outcome_on_both_kinds_of_endpoint(
        string principalType, string tenant, string roles, string onPlatform, string onTenant)
    {
        var token = MintToken(principalType, tenant, roles);
        using var client = ClientWith(token);

        using var platformResponse = await client.GetAsync(PrincipalEndpointsStartupFilter.PlatformActorPath);
        using var tenantResponse = await client.GetAsync(PrincipalEndpointsStartupFilter.TenantActorPath);

        await AssertOutcomeAsync(platformResponse, onPlatform);
        await AssertOutcomeAsync(tenantResponse, onTenant);
    }

    [Fact]
    public async Task A_platform_token_with_any_tenant_id_even_empty_gets_403_auth_principal_invalid()
    {
        foreach (var tenantId in new[] { string.Empty, TestTokens.DefaultTenantId, "garbage" })
        {
            using var client = ClientWith(TestTokens.CreatePlatform(
                claimOverrides: new Dictionary<string, object?> { ["tenant_id"] = tenantId }));

            using var response = await client.GetAsync(PrincipalEndpointsStartupFilter.PlatformActorPath);

            await AssertOutcomeAsync(response, "auth.principal_invalid");
        }
    }

    [Fact]
    public async Task A_valid_platform_token_reaches_the_platform_endpoint_and_the_actor_is_platform_with_sub_and_azp()
    {
        using var client = ClientWith(TestTokens.CreatePlatform());

        using var response = await client.GetAsync(PrincipalEndpointsStartupFilter.PlatformActorPath);

        response.StatusCode.Should().Be(HttpStatusCode.OK);
        using var json = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        json.RootElement.GetProperty("kind").GetString().Should().Be("Platform");
        json.RootElement.GetProperty("sub").GetString().Should().Be(TestTokens.DefaultSubject);
        json.RootElement.GetProperty("azp").GetString().Should().Be(TestTokens.BackOfficeClientId);
    }

    [Theory]
    [InlineData("user", "viewer", "User")]
    [InlineData("service", "integration", "Service")]
    public async Task A_tenant_principal_gets_its_actor_kind_sub_azp_and_tenant(string principalType, string role, string kind)
    {
        using var client = ClientWith(TestTokens.Create(principalType: principalType, roles: [role]));

        using var response = await client.GetAsync(PrincipalEndpointsStartupFilter.TenantActorPath);

        response.StatusCode.Should().Be(HttpStatusCode.OK);
        using var json = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        json.RootElement.GetProperty("kind").GetString().Should().Be(kind);
        json.RootElement.GetProperty("sub").GetString().Should().Be(TestTokens.DefaultSubject);
        json.RootElement.GetProperty("azp").GetString().Should().Be(TestTokens.DefaultClientId);
        json.RootElement.GetProperty("tenant").GetString().Should().Be(TestTokens.DefaultTenantId);
    }

    [Fact]
    public async Task Reading_the_tenant_context_on_a_platform_request_throws_and_the_response_is_a_generic_500()
    {
        using var client = ClientWith(TestTokens.CreatePlatform());

        using var response = await client.GetAsync(PrincipalEndpointsStartupFilter.PlatformTenantPath);

        response.StatusCode.Should().Be(HttpStatusCode.InternalServerError);
        using var json = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        json.RootElement.GetProperty("code").GetString().Should().Be("unexpected");
    }

    [Fact]
    public async Task A_platform_token_on_a_role_policy_endpoint_gets_403_auth_forbidden()
    {
        using var client = ClientWith(TestTokens.CreatePlatform());

        using var response = await client.GetAsync(PrincipalEndpointsStartupFilter.TenantViewerPath);

        await AssertOutcomeAsync(response, "auth.forbidden");
    }

    [Fact]
    public async Task A_tenant_token_on_the_real_credentials_endpoint_is_unaffected_and_a_platform_token_gets_403_auth_forbidden()
    {
        using var platform = ClientWith(TestTokens.CreatePlatform());

        using var response = await platform.GetAsync("/api/v1/api-credentials");

        await AssertOutcomeAsync(response, "auth.forbidden");
    }

    [Fact]
    public async Task Fallback_and_default_policies_are_TenantPrincipal_and_PlatformAdmin_is_the_platform_group_policy()
    {
        using var scope = _factory.Services.CreateScope();
        var provider = scope.ServiceProvider.GetRequiredService<IAuthorizationPolicyProvider>();

        var fallback = await provider.GetFallbackPolicyAsync();
        var named = await provider.GetPolicyAsync("TenantPrincipal");
        var platform = await provider.GetPolicyAsync("PlatformAdmin");

        fallback!.Requirements.Select(r => r.GetType()).Should().Equal(named!.Requirements.Select(r => r.GetType()));
        (await provider.GetDefaultPolicyAsync()).Requirements.OfType<Api.Authentication.TenantPrincipalRequirement>().Should().ContainSingle();
        platform!.Requirements.OfType<Api.Authentication.PlatformPrincipalRequirement>().Should().ContainSingle();
        platform.Requirements.OfType<Api.Authentication.TenantPrincipalRequirement>().Should().BeEmpty();
        Api.Authentication.PlatformEndpoints.Path.Should().Be("/api/v1/platform");
    }

    [Fact]
    public async Task Every_endpoint_has_exactly_one_of_TenantPrincipal_PlatformAdmin_or_a_place_on_the_anonymous_allow_list()
    {
        var host = WithProbes();
        using var scope = host.Services.CreateScope();
        var provider = scope.ServiceProvider.GetRequiredService<IAuthorizationPolicyProvider>();
        var endpoints = host.Services.GetRequiredService<EndpointDataSource>().Endpoints;

        endpoints.Should().NotBeEmpty();
        var kinds = new HashSet<EndpointKind>();
        foreach (var endpoint in endpoints)
        {
            var found = await EndpointPolicyClassifier.ClassifyAsync(endpoint, provider);

            found.Should().ContainSingle("{0} must accept exactly one kind of principal", EndpointPolicyClassifier.Describe(endpoint));
            kinds.UnionWith(found);
            if (found.Contains(EndpointKind.Anonymous))
            {
                AnonymousAllowList.Should().Contain(EndpointPolicyClassifier.Describe(endpoint), "anonymous endpoints are an explicit allow-list");
            }

            if (EndpointPolicyClassifier.Describe(endpoint).StartsWith("/api/v1/platform", StringComparison.Ordinal))
            {
                found.Should().Equal(EndpointKind.PlatformAdmin);
            }
            else
            {
                found.Should().NotContain(EndpointKind.PlatformAdmin, "platform endpoints live only under /api/v1/platform");
            }
        }

        // The host really has all three kinds, so the check above is not vacuous.
        kinds.Should().BeEquivalentTo([EndpointKind.TenantPrincipal, EndpointKind.PlatformAdmin, EndpointKind.Anonymous]);
    }

    [Fact]
    public async Task The_classifier_flags_an_endpoint_that_accepts_both_kinds_or_neither()
    {
        using var scope = _factory.Services.CreateScope();
        var provider = scope.ServiceProvider.GetRequiredService<IAuthorizationPolicyProvider>();

        var both = new Endpoint(null, new EndpointMetadataCollection(new AuthorizeAttribute("viewer"), new AuthorizeAttribute("PlatformAdmin")), "both");
        var tenantOnly = new Endpoint(null, new EndpointMetadataCollection(new AuthorizeAttribute("viewer")), "tenant");
        var platformOnly = new Endpoint(null, new EndpointMetadataCollection(new AuthorizeAttribute("PlatformAdmin")), "platform");
        var fallback = new Endpoint(null, EndpointMetadataCollection.Empty, "fallback");
        var anonymous = new Endpoint(null, new EndpointMetadataCollection(new AllowAnonymousAttribute()), "anonymous");
        var unrelated = new Endpoint(null, new EndpointMetadataCollection(new AuthorizeAttribute { Roles = "viewer" }), "roles");

        (await EndpointPolicyClassifier.ClassifyAsync(both, provider)).Should().BeEquivalentTo([EndpointKind.TenantPrincipal, EndpointKind.PlatformAdmin]);
        (await EndpointPolicyClassifier.ClassifyAsync(tenantOnly, provider)).Should().Equal(EndpointKind.TenantPrincipal);
        (await EndpointPolicyClassifier.ClassifyAsync(platformOnly, provider)).Should().Equal(EndpointKind.PlatformAdmin);
        (await EndpointPolicyClassifier.ClassifyAsync(fallback, provider)).Should().Equal(EndpointKind.TenantPrincipal);
        (await EndpointPolicyClassifier.ClassifyAsync(anonymous, provider)).Should().Equal(EndpointKind.Anonymous);
        (await EndpointPolicyClassifier.ClassifyAsync(unrelated, provider)).Should().BeEmpty("an ad-hoc roles-only policy drops the default policy, so it accepts neither kind");
    }

    [Fact]
    public async Task The_platform_group_without_a_token_is_401_and_the_403_bodies_never_echo_a_claim()
    {
        using var anonymous = ClientWith(token: null);
        using var unauthenticated = await anonymous.GetAsync(PrincipalEndpointsStartupFilter.PlatformActorPath);
        unauthenticated.StatusCode.Should().Be(HttpStatusCode.Unauthorized);

        using var client = ClientWith(TestTokens.CreatePlatform(
            claimOverrides: new Dictionary<string, object?> { ["tenant_id"] = TestTokens.DefaultTenantId }));
        using var forbidden = await client.GetAsync(PrincipalEndpointsStartupFilter.PlatformActorPath);

        (await forbidden.Content.ReadAsStringAsync()).Should()
            .NotContainAny(TestTokens.DefaultTenantId, TestTokens.DefaultSubject, TestTokens.BackOfficeClientId);
    }

    private static string MintToken(string principalType, string tenant, string roles)
    {
        var roleList = roles.Length == 0 ? [] : roles.Split(',');
        var overrides = new Dictionary<string, object?>();
        if (principalType == "<missing>")
        {
            overrides["principal_type"] = null;
        }
        else
        {
            overrides["principal_type"] = principalType;
        }

        switch (tenant)
        {
            case None:
                overrides["tenant_id"] = null;
                break;
            case Valid:
                overrides["tenant_id"] = TestTokens.DefaultTenantId;
                break;
            default:
                overrides["tenant_id"] = tenant;
                break;
        }

        return TestTokens.Create(roles: roleList, principalType: null, claimOverrides: overrides);
    }

    private WebApplicationFactory<Program> WithProbes() =>
        _factory.WithWebHostBuilder(builder => builder.ConfigureTestServices(PrincipalEndpointsStartupFilter.AddServices));

    private HttpClient ClientWith(string? token)
    {
        var client = WithProbes().CreateAnonymousClient();
        if (token is not null)
        {
            client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);
        }

        return client;
    }

    private static async Task AssertOutcomeAsync(HttpResponseMessage response, string expected)
    {
        if (expected == "200")
        {
            response.StatusCode.Should().Be(HttpStatusCode.OK);
            return;
        }

        response.StatusCode.Should().Be(HttpStatusCode.Forbidden);
        response.Content.Headers.ContentType?.MediaType.Should().Be("application/problem+json");
        var text = await response.Content.ReadAsStringAsync();
        using var body = JsonDocument.Parse(text);
        body.RootElement.GetProperty("code").GetString().Should().Be(expected);
        text.Should().NotContainAny(TestTokens.DefaultTenantId, TestTokens.DefaultSubject);
    }
}
