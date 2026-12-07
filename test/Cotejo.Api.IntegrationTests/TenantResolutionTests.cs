using System.Diagnostics;
using System.Net;
using System.Net.Http.Headers;
using System.Text.Json;
using Cotejo.Api.IntegrationTests.Infrastructure;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Testing;

namespace Cotejo.Api.IntegrationTests;

/// <summary>
/// Issue #123, ADR-0011 section 2 and ADR-0012 section 1: the tenant is resolved from the validated token at the
/// Api edge, the request fails closed before any handler, and the id never reaches logs or spans.
/// Same no-container setup as <see cref="AuthenticationTests"/>.
/// </summary>
public sealed class TenantResolutionTests : IDisposable
{
    private const string OtherTenantId = "00000000-5eed-0000-0000-0000000000ff";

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

    [Fact]
    public async Task Valid_token_exposes_the_same_tenant_id_to_the_handler()
    {
        using var client = ClientWith(TestTokens.Create());

        using var response = await client.GetAsync(TenantEndpointsStartupFilter.HandlerPath);

        response.StatusCode.Should().Be(HttpStatusCode.OK);
        (await response.Content.ReadAsStringAsync()).Should().Be(TestTokens.DefaultTenantId);
    }

    [Fact]
    public async Task Two_requests_with_different_tenants_each_see_their_own()
    {
        using var first = ClientWith(TestTokens.Create());
        using var second = ClientWith(TestTokens.Create(tenantId: OtherTenantId));

        var a = await first.GetStringAsync(TenantEndpointsStartupFilter.HandlerPath);
        var b = await second.GetStringAsync(TenantEndpointsStartupFilter.HandlerPath);

        a.Should().Be(TestTokens.DefaultTenantId);
        b.Should().Be(OtherTenantId);
    }

    [Fact]
    public async Task Missing_tenant_claim_gives_403_auth_tenant_missing_and_no_handler_runs()
    {
        var before = TenantEndpointsStartupFilter.HandlerCalls;
        using var client = ClientWith(TestTokens.Create(claimOverrides: Without("tenant_id")));

        using var response = await client.GetAsync(TenantEndpointsStartupFilter.HandlerPath);

        await AssertForbiddenAsync(response, "auth.tenant_missing");
        TenantEndpointsStartupFilter.HandlerCalls.Should().Be(before);
    }

    public static TheoryData<string, object> MalformedTenantClaims => new()
    {
        { "not a guid", "not-a-guid" },
        { "empty string", string.Empty },
        { "Guid.Empty", Guid.Empty.ToString("D") },
        { "braces format", "{00000000-5eed-0000-0000-000000000001}" },
        { "no hyphens", "000000005eed000000000000000000001".Remove(32) },
        { "number", 42 },
        { "boolean", true },
        { "array of two", new[] { TestTokens.DefaultTenantId, OtherTenantId } },
        { "array of the same value twice", new[] { TestTokens.DefaultTenantId, TestTokens.DefaultTenantId } },
        { "empty array", Array.Empty<string>() },
    };

    [Theory]
    [MemberData(nameof(MalformedTenantClaims))]
    public async Task Malformed_tenant_claim_gives_403_auth_tenant_invalid_and_no_handler_runs(string reason, object value)
    {
        var before = TenantEndpointsStartupFilter.HandlerCalls;
        using var client = ClientWith(TestTokens.Create(claimOverrides: new Dictionary<string, object?> { ["tenant_id"] = value }));

        using var response = await client.GetAsync(TenantEndpointsStartupFilter.HandlerPath);

        // An empty array carries no tenant at all: it is "missing" for the framework (no claim is emitted).
        var expected = reason == "empty array" ? "auth.tenant_missing" : "auth.tenant_invalid";
        await AssertForbiddenAsync(response, expected);
        TenantEndpointsStartupFilter.HandlerCalls.Should().Be(before, "{0}", reason);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("admin")]
    [InlineData("USER")]
    public async Task Missing_or_unknown_principal_type_gives_403_auth_principal_invalid(string? principalType)
    {
        var before = TenantEndpointsStartupFilter.HandlerCalls;
        using var client = ClientWith(TestTokens.Create(principalType: principalType));

        using var response = await client.GetAsync(TenantEndpointsStartupFilter.HandlerPath);

        await AssertForbiddenAsync(response, "auth.principal_invalid");
        TenantEndpointsStartupFilter.HandlerCalls.Should().Be(before);
    }

    [Theory]
    [InlineData("user", new[] { "viewer", "integration" })]
    [InlineData("service", new[] { "viewer" })]
    [InlineData("service", new string[0])]
    [InlineData("service", new[] { "integration", "viewer" })]
    public async Task Principal_type_inconsistent_with_the_roles_gives_403_auth_principal_invalid(string principalType, string[] roles)
    {
        using var client = ClientWith(TestTokens.Create(principalType: principalType, roles: roles));

        using var response = await client.GetAsync(TenantEndpointsStartupFilter.HandlerPath);

        await AssertForbiddenAsync(response, "auth.principal_invalid");
    }

    [Fact]
    public async Task Principal_type_is_checked_before_the_tenant_and_before_a_missing_role()
    {
        // ADR-0014 section 1 replaces the order of ADR-0011 section 2: principal_type first, then the claims it needs.
        using var client = ClientWith(TestTokens.Create(principalType: null, claimOverrides: Without("tenant_id")));

        using var response = await client.GetAsync(TenantEndpointsStartupFilter.ViewerPath);

        await AssertForbiddenAsync(response, "auth.principal_invalid");
    }

    [Fact]
    public async Task Tenant_failure_wins_over_a_missing_role_for_a_valid_principal_type()
    {
        using var client = ClientWith(TestTokens.Create(claimOverrides: Without("tenant_id")));

        using var response = await client.GetAsync(TenantEndpointsStartupFilter.ViewerPath);

        await AssertForbiddenAsync(response, "auth.tenant_missing");
    }

    [Fact]
    public async Task Service_token_with_only_the_integration_role_reaches_the_integration_policy_with_its_tenant()
    {
        using var client = ClientWith(TestTokens.Create(principalType: "service", roles: ["integration"]));

        using var response = await client.GetAsync(TenantEndpointsStartupFilter.IntegrationPath);

        response.StatusCode.Should().Be(HttpStatusCode.OK);
        (await response.Content.ReadAsStringAsync()).Should().Be(TestTokens.DefaultTenantId);
    }

    [Theory]
    [InlineData("viewer", TenantEndpointsStartupFilter.ViewerPath, HttpStatusCode.OK)]
    [InlineData("analyst", TenantEndpointsStartupFilter.ViewerPath, HttpStatusCode.Forbidden)]
    [InlineData("viewer", TenantEndpointsStartupFilter.IntegrationPath, HttpStatusCode.Forbidden)]
    public async Task Role_policies_named_as_in_ADR_0011_check_the_role_and_report_auth_forbidden(string role, string path, HttpStatusCode expected)
    {
        using var client = ClientWith(TestTokens.Create(roles: [role]));

        using var response = await client.GetAsync(path);

        response.StatusCode.Should().Be(expected);
        if (expected == HttpStatusCode.Forbidden)
        {
            await AssertForbiddenAsync(response, "auth.forbidden");
        }
    }

    [Fact]
    public async Task Tenant_is_never_taken_from_the_route_header_or_query()
    {
        using var client = ClientWith(TestTokens.Create());
        using var request = new HttpRequestMessage(
            HttpMethod.Get, $"{TenantEndpointsStartupFilter.RoutePath}/{OtherTenantId}?tenant_id={OtherTenantId}&tenantId={OtherTenantId}");
        request.Headers.TryAddWithoutValidation("X-Tenant-Id", OtherTenantId);
        request.Headers.TryAddWithoutValidation("tenant_id", OtherTenantId);

        using var response = await client.SendAsync(request);

        (await response.Content.ReadAsStringAsync()).Should().Be(TestTokens.DefaultTenantId);
    }

    [Fact]
    public async Task A_tenant_in_the_request_cannot_stand_in_for_a_missing_claim()
    {
        using var client = ClientWith(TestTokens.Create(claimOverrides: Without("tenant_id")));
        using var request = new HttpRequestMessage(HttpMethod.Get, $"{TenantEndpointsStartupFilter.HandlerPath}?tenant_id={OtherTenantId}");
        request.Headers.TryAddWithoutValidation("X-Tenant-Id", OtherTenantId);

        using var response = await client.SendAsync(request);

        await AssertForbiddenAsync(response, "auth.tenant_missing");
    }

    [Fact]
    public async Task Reading_the_tenant_when_none_was_resolved_returns_500_not_a_default()
    {
        using var client = ClientWith(token: null);

        using var response = await client.GetAsync(TenantEndpointsStartupFilter.AnonymousPath);

        response.StatusCode.Should().Be(HttpStatusCode.InternalServerError);
        var body = await response.Content.ReadAsStringAsync();
        body.Should().NotContain(Guid.Empty.ToString("D"));
        using var json = JsonDocument.Parse(body);
        json.RootElement.GetProperty("code").GetString().Should().Be("unexpected");
    }

    [Fact]
    public async Task Tenant_id_never_reaches_a_log_record_scope_or_span_tag_and_the_403_bodies_do_not_echo_it()
    {
        var collector = new FakeLogCollector();
        var tags = new List<string>();
        using var listener = new ActivityListener
        {
            ShouldListenTo = _ => true,
            Sample = (ref ActivityCreationOptions<ActivityContext> _) => ActivitySamplingResult.AllDataAndRecorded,
            ActivityStopped = activity =>
            {
                lock (tags)
                {
                    tags.AddRange(activity.TagObjects.Select(t => $"{t.Key}={t.Value}"));
                    tags.Add(activity.DisplayName);
                }
            },
        };
        ActivitySource.AddActivityListener(listener);

        var host = _factory.WithWebHostBuilder(builder => builder.ConfigureTestServices(services =>
        {
            TenantEndpointsStartupFilter.AddServices(services);
            services.AddLogging(logging => logging.AddProvider(new FakeLoggerProvider(collector)));
        }));
        using var ok = Authorized(host, TestTokens.Create());
        using var bad = Authorized(host, TestTokens.Create(claimOverrides: new Dictionary<string, object?> { ["tenant_id"] = $"x{TestTokens.DefaultTenantId}" }));

        using var okResponse = await ok.GetAsync(TenantEndpointsStartupFilter.HandlerPath);
        using var badResponse = await bad.GetAsync(TenantEndpointsStartupFilter.HandlerPath);

        okResponse.StatusCode.Should().Be(HttpStatusCode.OK);
        badResponse.StatusCode.Should().Be(HttpStatusCode.Forbidden);
        var logs = string.Join('\n', collector.GetSnapshot().Select(r =>
            $"{r.Message}|{string.Join(',', r.Scopes.Select(s => s?.ToString()))}|{string.Join(',', r.StructuredState?.Select(p => $"{p.Key}={p.Value}") ?? [])}"));
        string[] shapes = [TestTokens.DefaultTenantId, TestTokens.DefaultTenantId.Replace("-", string.Empty, StringComparison.Ordinal)];
        collector.GetSnapshot().Should().NotBeEmpty("the capture works");
        tags.Should().NotBeEmpty("the capture works");
        logs.Should().NotContainAny(shapes);
        string.Join('\n', tags).Should().NotContainAny(shapes);
        (await badResponse.Content.ReadAsStringAsync()).Should().NotContainAny(shapes);
    }

    // ---- Claim parsing on a principal: repeated claims cannot be minted as a JWT payload, but must still be rejected.

    [Fact]
    public void A_repeated_tenant_claim_on_the_principal_is_invalid()
    {
        var identity = new System.Security.Claims.ClaimsIdentity(
            [new("tenant_id", TestTokens.DefaultTenantId), new("tenant_id", TestTokens.DefaultTenantId)], "test");

        Authentication.TenantClaim.Read(new System.Security.Claims.ClaimsPrincipal(identity))
            .Should().Be(Authentication.TenantClaimResult.Invalid);
    }

    [Fact]
    public void Tenant_claim_in_upper_case_D_format_is_accepted_and_parsed()
    {
        var identity = new System.Security.Claims.ClaimsIdentity([new("tenant_id", TestTokens.DefaultTenantId.ToUpperInvariant())], "test");

        Authentication.TenantClaim.Read(new System.Security.Claims.ClaimsPrincipal(identity), out var tenantId)
            .Should().Be(Authentication.TenantClaimResult.Valid);
        tenantId.Should().Be(Guid.Parse(TestTokens.DefaultTenantId));
    }

    private static Dictionary<string, object?> Without(string claim) => new() { [claim] = null };

    private HttpClient ClientWith(string? token)
    {
        var host = _factory.WithWebHostBuilder(builder =>
            builder.ConfigureTestServices(TenantEndpointsStartupFilter.AddServices));
        var client = host.CreateAnonymousClient();
        if (token is not null)
        {
            client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);
        }

        return client;
    }

    private static HttpClient Authorized(Microsoft.AspNetCore.Mvc.Testing.WebApplicationFactory<Program> host, string token)
    {
        var client = host.CreateAnonymousClient();
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);
        return client;
    }

    private static async Task AssertForbiddenAsync(HttpResponseMessage response, string code)
    {
        response.StatusCode.Should().Be(HttpStatusCode.Forbidden);
        response.Content.Headers.ContentType?.MediaType.Should().Be("application/problem+json");
        var text = await response.Content.ReadAsStringAsync();
        using var body = JsonDocument.Parse(text);
        body.RootElement.GetProperty("status").GetInt32().Should().Be(403);
        body.RootElement.GetProperty("code").GetString().Should().Be(code);
        body.RootElement.TryGetProperty("traceId", out _).Should().BeFalse();
        text.Should().NotContainAny(TestTokens.DefaultTenantId, OtherTenantId, TestTokens.DefaultSubject);
    }
}
