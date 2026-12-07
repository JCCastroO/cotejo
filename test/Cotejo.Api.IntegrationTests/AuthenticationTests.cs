using System.Net;
using System.Net.Http.Headers;
using System.Text.Json;
using Cotejo.Api.IntegrationTests.Infrastructure;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using Microsoft.IdentityModel.Tokens;

namespace Cotejo.Api.IntegrationTests;

/// <summary>
/// Task #119, ADR-0011 sections 2 and 9: JWT bearer validation, fallback policy and 401/403 ProblemDetails.
/// Needs no containers: tokens are minted with a test key, the database migration is off and no endpoint here
/// reaches PostgreSQL, Redis or RabbitMQ (their clients connect lazily).
/// </summary>
public sealed class AuthenticationTests : IDisposable
{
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
    public async Task Valid_token_reaches_the_protected_endpoint()
    {
        using var client = ClientWith(TestTokens.Create());

        using var response = await client.GetAsync(AuthEndpointsStartupFilter.ProtectedPath);

        response.StatusCode.Should().Be(HttpStatusCode.OK);
    }

    [Fact]
    public async Task Missing_token_returns_401_problem_json_with_code_and_WWW_Authenticate_Bearer()
    {
        using var client = ClientWith(token: null);

        using var response = await client.GetAsync(AuthEndpointsStartupFilter.ProtectedPath);

        await AssertUnauthenticatedAsync(response, AuthEndpointsStartupFilter.ProtectedPath);
    }

    [Theory]
    [MemberData(nameof(InvalidTokens))]
    public async Task Invalid_token_returns_401_problem_json_with_the_same_generic_body(string reason, string token)
    {
        using var client = ClientWith(token);

        using var response = await client.GetAsync(AuthEndpointsStartupFilter.ProtectedPath);

        await AssertUnauthenticatedAsync(response, AuthEndpointsStartupFilter.ProtectedPath);
        var text = await response.Content.ReadAsStringAsync();
        text.Should().NotContain(token, "the token is never echoed ({0})", reason);
        text.Should().NotContainAny(TestTokens.DefaultSubject, TestTokens.DefaultTenantId, "IDX", "expired", "issuer", "audience", "signature");
    }

    public static TheoryData<string, string> InvalidTokens => new()
    {
        { "expired", TestTokens.Create(notBefore: DateTime.UtcNow.AddMinutes(-20), expires: DateTime.UtcNow.AddMinutes(-10)) },
        { "wrong issuer", TestTokens.Create(issuer: "https://keycloak.test/realms/other") },
        { "wrong audience", TestTokens.Create(audience: "another-api") },
        { "bad signature", TestTokens.Create(key: TestTokens.OtherKey) },
        { "garbage", "not-a-jwt" },
    };

    [Fact]
    public async Task Token_expired_within_the_30_second_clock_skew_is_still_accepted()
    {
        var token = TestTokens.Create(
            notBefore: DateTime.UtcNow.AddMinutes(-5), expires: DateTime.UtcNow.AddSeconds(-10));
        using var client = ClientWith(token);

        using var response = await client.GetAsync(AuthEndpointsStartupFilter.ProtectedPath);

        response.StatusCode.Should().Be(HttpStatusCode.OK);
    }

    [Fact]
    public async Task Unknown_route_without_a_token_returns_401_not_404()
    {
        using var client = ClientWith(token: null);

        using var response = await client.GetAsync("/api/v1/does-not-exist");

        await AssertUnauthenticatedAsync(response, "/api/v1/does-not-exist");
    }

    [Fact]
    public async Task Unknown_route_with_a_valid_token_returns_404()
    {
        using var client = ClientWith(TestTokens.Create());

        using var response = await client.GetAsync("/api/v1/does-not-exist");

        response.StatusCode.Should().Be(HttpStatusCode.NotFound);
    }

    [Fact]
    public async Task Root_hello_world_endpoint_is_gone()
    {
        using var anonymous = ClientWith(token: null);
        using var authenticated = ClientWith(TestTokens.Create());

        using var withoutToken = await anonymous.GetAsync("/");
        using var withToken = await authenticated.GetAsync("/");

        withoutToken.StatusCode.Should().Be(HttpStatusCode.Unauthorized);
        withToken.StatusCode.Should().Be(HttpStatusCode.NotFound);
    }

    [Fact]
    public async Task Authenticated_user_without_the_required_role_gets_403_problem_json_with_auth_forbidden()
    {
        using var client = ClientWith(TestTokens.Create(roles: ["viewer"]));

        using var response = await client.GetAsync(AuthEndpointsStartupFilter.RolePath);

        response.StatusCode.Should().Be(HttpStatusCode.Forbidden);
        response.Content.Headers.ContentType?.MediaType.Should().Be("application/problem+json");
        using var body = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        body.RootElement.GetProperty("status").GetInt32().Should().Be(403);
        body.RootElement.GetProperty("code").GetString().Should().Be("auth.forbidden");
        body.RootElement.TryGetProperty("traceId", out _).Should().BeFalse();
        (await response.Content.ReadAsStringAsync()).Should().NotContain(TestTokens.DefaultSubject);
    }

    [Fact]
    public async Task Role_claim_type_is_roles_so_a_token_with_the_role_is_allowed()
    {
        using var client = ClientWith(TestTokens.Create(roles: [AuthEndpointsStartupFilter.RequiredRole]));

        using var response = await client.GetAsync(AuthEndpointsStartupFilter.RolePath);

        response.StatusCode.Should().Be(HttpStatusCode.OK);
    }

    [Fact]
    public async Task Alive_endpoint_returns_200_without_a_token()
    {
        using var client = ClientWith(token: null);

        using var response = await client.GetAsync("/alive");

        response.StatusCode.Should().Be(HttpStatusCode.OK);
    }

    [Fact]
    public async Task OpenApi_document_and_Swagger_UI_are_anonymous_in_Development()
    {
        using var client = ClientWith(token: null);

        using var document = await client.GetAsync("/openapi/v1.json");
        using var swagger = await client.GetAsync("/swagger/index.html");

        document.StatusCode.Should().Be(HttpStatusCode.OK);
        swagger.StatusCode.Should().Be(HttpStatusCode.OK);
    }

    /// <summary>
    /// Middleware order: Swagger UI is registered before authentication in Development (so it is anonymous) and
    /// is not registered at all elsewhere, so there the fallback policy answers 401 before any 404.
    /// </summary>
    [Theory]
    [InlineData("/openapi/v1.json")]
    [InlineData("/swagger")]
    [InlineData("/swagger/index.html")]
    public async Task Documentation_routes_outside_Development_without_a_token_return_401(string path)
    {
        await using var production = _factory.WithWebHostBuilder(b => b.UseEnvironment("Production"));
        using var client = production.CreateAnonymousClient();

        using var response = await client.GetAsync(path);

        response.StatusCode.Should().Be(HttpStatusCode.Unauthorized);
    }

    [Fact]
    public async Task Health_endpoints_outside_Development_are_not_mapped_so_without_a_token_they_return_401()
    {
        await using var production = _factory.WithWebHostBuilder(b => b.UseEnvironment("Production"));
        using var client = production.CreateAnonymousClient();

        using var response = await client.GetAsync("/health");

        response.StatusCode.Should().Be(HttpStatusCode.Unauthorized);
    }

    [Fact]
    public void Jwt_options_follow_the_token_contract()
    {
        var options = _factory.Services.GetRequiredService<IOptionsMonitor<Microsoft.AspNetCore.Authentication.JwtBearer.JwtBearerOptions>>()
            .Get(Microsoft.AspNetCore.Authentication.JwtBearer.JwtBearerDefaults.AuthenticationScheme);

        options.IncludeErrorDetails.Should().BeFalse();
        options.TokenValidationParameters.RoleClaimType.Should().Be("roles");
        options.TokenValidationParameters.ClockSkew.Should().Be(TimeSpan.FromSeconds(30));
        options.TokenValidationParameters.ValidIssuer.Should().Be(TestTokens.Issuer);
        options.TokenValidationParameters.ValidAudience.Should().Be(TestTokens.Audience);
        options.TokenValidationParameters.ValidateLifetime.Should().BeTrue();
        options.TokenValidationParameters.ValidAlgorithms.Should().NotContain(SecurityAlgorithms.HmacSha256);
    }

    [Theory]
    [InlineData("Authentication:Authority")]
    [InlineData("Authentication:Audience")]
    public void Missing_settings_outside_Development_stop_the_host(string key)
    {
        using var production = _factory.WithWebHostBuilder(b =>
        {
            b.UseEnvironment("Production");
            b.UseSetting(key, string.Empty);
        });

        var start = () => production.CreateClient();

        start.Should().Throw<OptionsValidationException>().WithMessage($"*{key}*");
    }

    [Fact]
    public void RequireHttpsMetadata_false_outside_Development_stops_the_host()
    {
        using var production = _factory.WithWebHostBuilder(b =>
        {
            b.UseEnvironment("Production");
            b.UseSetting("Authentication:RequireHttpsMetadata", "false");
        });

        var start = () => production.CreateClient();

        start.Should().Throw<OptionsValidationException>().WithMessage("*RequireHttpsMetadata*");
    }

    [Fact]
    public void RequireHttpsMetadata_is_false_in_Development_only()
    {
        using var development = _factory.WithWebHostBuilder(_ => { });
        using var production = _factory.WithWebHostBuilder(b => b.UseEnvironment("Production"));

        RequireHttps(development).Should().BeFalse();
        RequireHttps(production).Should().BeTrue();
    }

    private static bool RequireHttps(WebApplicationFactory<Program> host) =>
        host.Services.GetRequiredService<IOptionsMonitor<Microsoft.AspNetCore.Authentication.JwtBearer.JwtBearerOptions>>()
            .Get(Microsoft.AspNetCore.Authentication.JwtBearer.JwtBearerDefaults.AuthenticationScheme)
            .RequireHttpsMetadata;

    private HttpClient ClientWith(string? token)
    {
        var host = _factory.WithWebHostBuilder(builder =>
            builder.ConfigureTestServices(services =>
                services.AddSingleton<IStartupFilter, AuthEndpointsStartupFilter>()));
        var client = host.CreateAnonymousClient();
        if (token is not null)
        {
            client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);
        }

        return client;
    }

    private static async Task AssertUnauthenticatedAsync(HttpResponseMessage response, string path)
    {
        response.StatusCode.Should().Be(HttpStatusCode.Unauthorized);
        response.Headers.WwwAuthenticate.Select(h => h.ToString()).Should().ContainSingle().Which.Should().Be("Bearer");
        response.Content.Headers.ContentType?.MediaType.Should().Be("application/problem+json");
        using var body = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        var root = body.RootElement;
        root.GetProperty("status").GetInt32().Should().Be(401);
        root.GetProperty("code").GetString().Should().Be("auth.unauthenticated");
        root.GetProperty("instance").GetString().Should().Be(path);
        root.TryGetProperty("traceId", out _).Should().BeFalse();
    }
}
