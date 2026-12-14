using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Cotejo.Api.IntegrationTests.Infrastructure;
using Cotejo.Application.Tenancy;
using Cotejo.Domain.Results;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;

namespace Cotejo.Api.IntegrationTests;

/// <summary>
/// Issue #132, ADR-0013 section 8: <c>POST .../{clientId}/rotate</c> and <c>DELETE .../{clientId}</c> through the real
/// pipeline, with the identity provider replaced by <see cref="FakeIdentity"/>. That the old secret gets
/// <c>invalid_client</c> is proved against a real Keycloak in <c>TenantClientManagerKeycloakTests</c>.
/// </summary>
[Collection(ApiCollection.Name)]
public sealed class ApiCredentialRotateRevokeTests(ApiFixture api)
{
    private const string Path = "/api/v1/api-credentials";
    private const string KeycloakBody = "{\"error\":\"keycloak-body-planted-9d1e\"}";
    private static readonly string TenantA = TestTokens.DefaultTenantId;
    private static readonly string TenantB = "00000000-5eed-0000-0000-0000000000b2";

    // ---- AC 1: rotate

    [Fact]
    public async Task Rotate_returns_200_with_the_new_secret_once_and_no_cache_headers()
    {
        var identity = new FakeIdentity();
        var clientId = Seed(identity, TenantA);
        await using var host = CreateHost(identity);
        using var client = ClientFor(host, roles: ["tenant-admin"]);

        using var response = await client.PostAsync($"{Path}/{clientId}/rotate", content: null);

        response.StatusCode.Should().Be(HttpStatusCode.OK);
        response.Headers.CacheControl!.NoStore.Should().BeTrue();
        response.Headers.Pragma.ToString().Should().Be("no-cache");
        using var body = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        body.RootElement.GetProperty("clientId").GetString().Should().Be(clientId);
        body.RootElement.GetProperty("clientSecret").GetString().Should().Be(FakeIdentity.Secret);
        body.RootElement.GetProperty("rotatedAt").GetDateTimeOffset().Should().BeCloseTo(DateTimeOffset.UtcNow, TimeSpan.FromMinutes(1));
    }

    [Fact]
    public async Task The_list_after_a_rotation_still_has_no_secret()
    {
        var identity = new FakeIdentity();
        var clientId = Seed(identity, TenantA);
        await using var host = CreateHost(identity);
        using var client = ClientFor(host, roles: ["tenant-admin"]);
        (await client.PostAsync($"{Path}/{clientId}/rotate", content: null)).StatusCode.Should().Be(HttpStatusCode.OK);

        var list = await client.GetStringAsync(Path);

        list.Should().NotContain(FakeIdentity.Secret).And.NotContainEquivalentOf("secret");
    }

    // ---- AC 2: revoke and 404

    [Fact]
    public async Task Revoke_deletes_the_credential_and_answers_204()
    {
        var identity = new FakeIdentity();
        var clientId = Seed(identity, TenantA);
        await using var host = CreateHost(identity);
        using var client = ClientFor(host, roles: ["tenant-admin"]);

        using var response = await client.DeleteAsync($"{Path}/{clientId}");

        response.StatusCode.Should().Be(HttpStatusCode.NoContent);
        identity.For(Guid.Parse(TenantA)).Should().BeEmpty();
    }

    [Theory]
    [InlineData("rotate")]
    [InlineData("revoke")]
    public async Task Another_tenants_id_gives_404_and_leaves_it_untouched(string action)
    {
        var identity = new FakeIdentity();
        var foreign = Seed(identity, TenantB);
        await using var host = CreateHost(identity);
        using var client = ClientFor(host, roles: ["tenant-admin"], tenantId: TenantA);

        using var response = await SendAsync(client, action, foreign);

        await AssertProblemAsync(response, HttpStatusCode.NotFound, "api_credentials.not_found");
        identity.For(Guid.Parse(TenantB)).Should().ContainSingle();
        identity.CallTenants.Should().OnlyContain(id => id == Guid.Parse(TenantA));
    }

    [Theory]
    [InlineData("rotate")]
    [InlineData("revoke")]
    public async Task An_unknown_id_gives_404(string action)
    {
        await using var host = CreateHost(new FakeIdentity());
        using var client = ClientFor(host, roles: ["tenant-admin"]);

        using var response = await SendAsync(client, action, CredentialClientId.Generate());

        await AssertProblemAsync(response, HttpStatusCode.NotFound, "api_credentials.not_found");
    }

    [Theory]
    [InlineData("rotate")]
    [InlineData("revoke")]
    [InlineData("cotejo-api")]
    public async Task A_malformed_or_platform_id_gives_404_without_calling_the_provider(string id)
    {
        var identity = new FakeIdentity();
        await using var host = CreateHost(identity);
        using var client = ClientFor(host, roles: ["tenant-admin"]);

        using var rotate = await client.PostAsync($"{Path}/{id}/rotate", content: null);
        using var revoke = await client.DeleteAsync($"{Path}/{id}");

        await AssertProblemAsync(rotate, HttpStatusCode.NotFound, "api_credentials.not_found");
        await AssertProblemAsync(revoke, HttpStatusCode.NotFound, "api_credentials.not_found");
        identity.CallCount.Should().Be(0);
    }

    [Fact]
    public async Task An_already_revoked_id_gives_404_so_revoke_is_idempotent_in_effect()
    {
        var identity = new FakeIdentity();
        var clientId = Seed(identity, TenantA);
        await using var host = CreateHost(identity);
        using var client = ClientFor(host, roles: ["tenant-admin"]);

        using var first = await client.DeleteAsync($"{Path}/{clientId}");
        using var second = await client.DeleteAsync($"{Path}/{clientId}");
        using var rotateAfter = await client.PostAsync($"{Path}/{clientId}/rotate", content: null);

        first.StatusCode.Should().Be(HttpStatusCode.NoContent);
        await AssertProblemAsync(second, HttpStatusCode.NotFound, "api_credentials.not_found");
        await AssertProblemAsync(rotateAfter, HttpStatusCode.NotFound, "api_credentials.not_found");
        identity.For(Guid.Parse(TenantA)).Should().BeEmpty();
    }

    // ---- AC 3: tokens live until exp

    [Fact]
    public async Task A_token_issued_before_the_revoke_is_still_accepted_after_it_until_exp_plus_the_clock_skew()
    {
        var identity = new FakeIdentity();
        var clientId = Seed(identity, TenantA);
        await using var host = CreateHost(identity);
        var now = DateTime.UtcNow;
        string TokenExpiringIn(TimeSpan lifetime) =>
            TestTokens.Create(roles: ["tenant-admin"], notBefore: now.AddMinutes(-5), expires: now.Add(lifetime));
        using var beforeRevoke = ClientWith(host, TokenExpiringIn(TimeSpan.FromMinutes(5)));
        using var expiredWithinSkew = ClientWith(host, TokenExpiringIn(TimeSpan.FromSeconds(-20)));
        using var expiredBeyondSkew = ClientWith(host, TokenExpiringIn(TimeSpan.FromSeconds(-60)));

        (await beforeRevoke.DeleteAsync($"{Path}/{clientId}")).StatusCode.Should().Be(HttpStatusCode.NoContent);

        // Cotejo validates the JWT locally: nothing asks the provider whether the client still exists.
        (await beforeRevoke.GetAsync(Path)).StatusCode.Should().Be(HttpStatusCode.OK, "the token lives until exp");
        (await expiredWithinSkew.GetAsync(Path)).StatusCode.Should().Be(HttpStatusCode.OK, "the 30 s clock skew still applies");
        (await expiredBeyondSkew.GetAsync(Path)).StatusCode.Should().Be(HttpStatusCode.Unauthorized, "past exp plus the skew it is refused");
    }

    // ---- AC 4: 401 and 403

    [Fact]
    public async Task A_machine_token_gets_403_auth_forbidden_and_the_provider_is_not_called()
    {
        var identity = new FakeIdentity();
        var clientId = Seed(identity, TenantA);
        await using var host = CreateHost(identity);
        using var client = ClientFor(host, roles: ["integration"], principalType: "service");

        using var rotate = await client.PostAsync($"{Path}/{clientId}/rotate", content: null);
        using var revoke = await client.DeleteAsync($"{Path}/{clientId}");

        await AssertProblemAsync(rotate, HttpStatusCode.Forbidden, "auth.forbidden");
        await AssertProblemAsync(revoke, HttpStatusCode.Forbidden, "auth.forbidden");
        identity.CallCount.Should().Be(0);
        identity.For(Guid.Parse(TenantA)).Should().ContainSingle();
    }

    [Theory]
    [InlineData("viewer")]
    [InlineData("analyst")]
    public async Task Viewer_and_analyst_get_403_auth_forbidden(string role)
    {
        var identity = new FakeIdentity();
        var clientId = Seed(identity, TenantA);
        await using var host = CreateHost(identity);
        using var client = ClientFor(host, roles: [role]);

        using var rotate = await client.PostAsync($"{Path}/{clientId}/rotate", content: null);
        using var revoke = await client.DeleteAsync($"{Path}/{clientId}");

        await AssertProblemAsync(rotate, HttpStatusCode.Forbidden, "auth.forbidden");
        await AssertProblemAsync(revoke, HttpStatusCode.Forbidden, "auth.forbidden");
        identity.CallCount.Should().Be(0);
    }

    [Fact]
    public async Task Without_a_token_both_endpoints_answer_401()
    {
        await using var host = CreateHost(new FakeIdentity());
        using var client = host.CreateAnonymousClient();
        var clientId = CredentialClientId.Generate();

        using var rotate = await client.PostAsync($"{Path}/{clientId}/rotate", content: null);
        using var revoke = await client.DeleteAsync($"{Path}/{clientId}");

        rotate.StatusCode.Should().Be(HttpStatusCode.Unauthorized);
        revoke.StatusCode.Should().Be(HttpStatusCode.Unauthorized);
    }

    // ---- tenant only from ITenantContext

    [Theory]
    [InlineData("rotate")]
    [InlineData("revoke")]
    public async Task A_query_gives_400_and_headers_are_ignored(string action)
    {
        var identity = new FakeIdentity();
        var clientId = Seed(identity, TenantA);
        await using var host = CreateHost(identity);
        using var client = ClientFor(host, roles: ["tenant-admin"], tenantId: TenantA);
        client.DefaultRequestHeaders.Add("X-Tenant-Id", TenantB);

        using var withQuery = await SendAsync(client, action, $"{clientId}", query: $"?tenantId={TenantB}");

        await AssertProblemAsync(withQuery, HttpStatusCode.BadRequest, "api_credentials.parameter_not_allowed");
        identity.CallCount.Should().Be(0);
    }

    // ---- Keycloak failures and transactions

    [Theory]
    [InlineData("rotate")]
    [InlineData("revoke")]
    public async Task Identity_unavailable_gives_503_with_Retry_After(string action)
    {
        var failure = Error.Unavailable("identity.unavailable", "The identity provider is unavailable.");
        var identity = new FakeIdentity { RotateFailure = failure, RevokeFailure = failure };
        var clientId = Seed(identity, TenantA);
        await using var host = CreateHost(identity);
        using var client = ClientFor(host, roles: ["tenant-admin"]);

        using var response = await SendAsync(client, action, clientId);

        await AssertProblemAsync(response, HttpStatusCode.ServiceUnavailable, "identity.unavailable");
        response.Headers.RetryAfter!.Delta.Should().Be(TimeSpan.FromSeconds(30));
    }

    [Theory]
    [InlineData("rotate")]
    [InlineData("revoke")]
    public async Task An_unexpected_identity_error_gives_500_without_the_Keycloak_body(string action)
    {
        var failure = Error.Unexpected("identity.unexpected_response", "Keycloak said " + KeycloakBody);
        var identity = new FakeIdentity { RotateFailure = failure, RevokeFailure = failure };
        var clientId = Seed(identity, TenantA);
        await using var host = CreateHost(identity);
        using var client = ClientFor(host, roles: ["tenant-admin"]);

        using var response = await SendAsync(client, action, clientId);

        var text = await AssertProblemAsync(response, HttpStatusCode.InternalServerError, "identity.unexpected_response");
        text.Should().NotContain("keycloak-body-planted").And.NotContain("Keycloak said");
        response.Headers.Contains("Retry-After").Should().BeFalse();
    }

    [Theory]
    [InlineData("rotate")]
    [InlineData("revoke")]
    public async Task No_database_transaction_is_open_while_the_identity_provider_is_called(string action)
    {
        var identity = new FakeIdentity();
        var clientId = Seed(identity, TenantA);
        await using var host = CreateHost(identity);
        using var client = ClientFor(host, roles: ["tenant-admin"]);

        using var response = await SendAsync(client, action, clientId);

        response.IsSuccessStatusCode.Should().BeTrue();
        identity.CallCount.Should().BeGreaterThanOrEqualTo(1);
        identity.TransactionWasOpenDuringACall.Should().BeFalse();
    }

    // ---- OpenAPI

    [Fact]
    public async Task The_OpenAPI_document_describes_both_operations_and_the_330_second_window()
    {
        await using var host = CreateHost(new FakeIdentity());
        using var client = host.CreateAnonymousClient();

        using var document = JsonDocument.Parse(await client.GetStringAsync("/openapi/v1.json"));
        var paths = document.RootElement.GetProperty("paths");

        var rotate = paths.GetProperty($"{Path}/{{clientId}}/rotate").GetProperty("post");
        rotate.GetProperty("description").GetString().Should().Contain("returned once");
        rotate.GetProperty("responses").TryGetProperty("200", out _).Should().BeTrue();
        var revoke = paths.GetProperty($"{Path}/{{clientId}}").GetProperty("delete");
        revoke.GetProperty("description").GetString().Should().Contain("330 s");
        revoke.GetProperty("responses").TryGetProperty("204", out _).Should().BeTrue();
        revoke.GetProperty("responses").TryGetProperty("404", out _).Should().BeTrue();
        document.RootElement.GetProperty("components").GetProperty("schemas").GetProperty("RotatedApiCredentialResponse")
            .GetProperty("properties").GetProperty("clientSecret").GetProperty("description").GetString()
            .Should().Contain("returned once");
    }

    // ---- helpers

    private static string Seed(FakeIdentity identity, string tenantId)
    {
        var clientId = CredentialClientId.Generate();
        identity.Add(Guid.Parse(tenantId), new CredentialSummary(clientId, "ERP", DateTimeOffset.UtcNow));
        return clientId;
    }

    private static Task<HttpResponseMessage> SendAsync(HttpClient client, string action, string clientId, string query = "") =>
        action == "rotate"
            ? client.PostAsync($"{Path}/{clientId}/rotate{query}", content: null)
            : client.DeleteAsync($"{Path}/{clientId}{query}");

    private WebApplicationFactory<Program> CreateHost(FakeIdentity identity) =>
        api.Factory.WithWebHostBuilder(builder =>
            builder.ConfigureTestServices(services => FakeIdentity.Install(services, identity)));

    private static HttpClient ClientFor(
        WebApplicationFactory<Program> host, string[] roles, string principalType = "user", string? tenantId = null) =>
        ClientWith(
            host,
            TestTokens.Create(
                tenantId: tenantId ?? TestTokens.DefaultTenantId,
                roles: roles,
                principalType: principalType));

    private static HttpClient ClientWith(WebApplicationFactory<Program> host, string token)
    {
        var client = host.CreateClient();
        client.DefaultRequestHeaders.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", token);
        return client;
    }

    private static async Task<string> AssertProblemAsync(HttpResponseMessage response, HttpStatusCode status, string code)
    {
        response.StatusCode.Should().Be(status);
        response.Content.Headers.ContentType?.MediaType.Should().Be("application/problem+json");
        var text = await response.Content.ReadAsStringAsync();
        JsonDocument.Parse(text).RootElement.GetProperty("code").GetString().Should().Be(code);
        return text;
    }
}
