using System.Net;
using System.Net.Http.Json;
using System.Reflection;
using System.Text.Json;
using Cotejo.Api.IntegrationTests.Infrastructure;
using Cotejo.Api.Tenancy;
using Cotejo.Application.Abstractions.Telemetry;
using Cotejo.Application.Tenancy;
using Cotejo.Application.Tenancy.ApiCredentials;
using Cotejo.Data;
using Cotejo.Data.Messaging;
using Cotejo.Domain.Results;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace Cotejo.Api.IntegrationTests;

/// <summary>
/// Issue #131, ADR-0013: <c>POST</c> and <c>GET /api/v1/api-credentials</c> through the real pipeline, with the
/// identity provider replaced by <see cref="FakeIdentity"/> (the adapter has its own tests) and a real PostgreSQL
/// for the outbox check.
/// </summary>
[Collection(ApiCollection.Name)]
public sealed class ApiCredentialEndpointsTests(ApiFixture api)
{
    private const string Path = "/api/v1/api-credentials";
    private const string PlantedLabel = "Planted label 4417";
    private const string KeycloakBody = "{\"error\":\"keycloak-body-planted-9d1e\"}";
    private static readonly string TenantA = TestTokens.DefaultTenantId;
    private static readonly string TenantB = "00000000-5eed-0000-0000-0000000000b2";

    // ---- AC 1: access

    [Fact]
    public async Task Tenant_admin_user_can_create_and_list()
    {
        await using var host = CreateHost(new FakeIdentity());
        using var client = ClientFor(host, roles: ["tenant-admin"]);

        using var created = await client.PostAsJsonAsync(Path, new { label = "ERP" });
        using var listed = await client.GetAsync(Path);

        created.StatusCode.Should().Be(HttpStatusCode.Created);
        listed.StatusCode.Should().Be(HttpStatusCode.OK);
    }

    [Fact]
    public async Task A_machine_token_gets_403_auth_forbidden_on_create_and_list_and_the_provider_is_not_called()
    {
        var identity = new FakeIdentity();
        await using var host = CreateHost(identity);
        using var client = ClientFor(host, roles: ["integration"], principalType: "service");

        using var post = await client.PostAsJsonAsync(Path, new { label = "ERP" });
        using var get = await client.GetAsync(Path);

        await AssertProblemAsync(post, HttpStatusCode.Forbidden, "auth.forbidden");
        await AssertProblemAsync(get, HttpStatusCode.Forbidden, "auth.forbidden");
        identity.CallCount.Should().Be(0);
    }

    [Theory]
    [InlineData("viewer")]
    [InlineData("analyst")]
    public async Task Viewer_and_analyst_get_403_auth_forbidden_on_create_and_list(string role)
    {
        var identity = new FakeIdentity();
        await using var host = CreateHost(identity);
        using var client = ClientFor(host, roles: [role]);

        using var post = await client.PostAsJsonAsync(Path, new { label = "ERP" });
        using var get = await client.GetAsync(Path);

        await AssertProblemAsync(post, HttpStatusCode.Forbidden, "auth.forbidden");
        await AssertProblemAsync(get, HttpStatusCode.Forbidden, "auth.forbidden");
        identity.CallCount.Should().Be(0);
    }

    [Fact]
    public async Task Without_a_token_the_endpoints_answer_401()
    {
        await using var host = CreateHost(new FakeIdentity());
        using var client = host.CreateAnonymousClient();

        using var post = await client.PostAsJsonAsync(Path, new { label = "ERP" });

        post.StatusCode.Should().Be(HttpStatusCode.Unauthorized);
    }

    // ---- AC 2: the tenant only from ITenantContext

    [Fact]
    public async Task A_tenantId_member_in_the_body_gives_400_and_nothing_is_created()
    {
        var identity = new FakeIdentity();
        await using var host = CreateHost(identity);
        using var client = ClientFor(host, roles: ["tenant-admin"]);

        using var response = await client.PostAsJsonAsync(Path, new { label = "ERP", tenantId = TenantB });

        response.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        identity.CallCount.Should().Be(0);
        identity.For(Guid.Parse(TenantB)).Should().BeEmpty();
    }

    [Theory]
    [InlineData("POST")]
    [InlineData("GET")]
    public async Task A_tenantId_in_the_query_gives_400_problem_details_and_nothing_is_called(string method)
    {
        var identity = new FakeIdentity();
        await using var host = CreateHost(identity);
        using var client = ClientFor(host, roles: ["tenant-admin"]);
        using var request = new HttpRequestMessage(new HttpMethod(method), $"{Path}?tenantId={TenantB}");
        if (method == "POST")
        {
            request.Content = JsonContent.Create(new { label = "ERP" });
        }

        using var response = await client.SendAsync(request);

        await AssertProblemAsync(response, HttpStatusCode.BadRequest, "api_credentials.parameter_not_allowed");
        identity.CallCount.Should().Be(0);
    }

    [Fact]
    public async Task A_request_cannot_target_another_tenant_by_header_body_or_query()
    {
        var identity = new FakeIdentity();
        await using var host = CreateHost(identity);
        using var client = ClientFor(host, roles: ["tenant-admin"], tenantId: TenantA);
        client.DefaultRequestHeaders.Add("X-Tenant-Id", TenantB);
        client.DefaultRequestHeaders.Add("tenant_id", TenantB);

        using var created = await client.PostAsJsonAsync(Path, new { label = "ERP" });
        using var withBody = await client.PostAsJsonAsync(Path, new { label = "ERP", tenantId = TenantB });
        using var withQuery = await client.GetAsync($"{Path}?tenantId={TenantB}");

        created.StatusCode.Should().Be(HttpStatusCode.Created, "headers are ignored");
        withBody.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        withQuery.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        identity.For(Guid.Parse(TenantA)).Should().ContainSingle();
        identity.For(Guid.Parse(TenantB)).Should().BeEmpty();
        identity.CallTenants.Should().OnlyContain(id => id == Guid.Parse(TenantA));
    }

    // ---- AC 3: create response

    [Fact]
    public async Task Create_returns_201_with_the_secret_once_and_no_cache_headers()
    {
        await using var host = CreateHost(new FakeIdentity());
        using var client = ClientFor(host, roles: ["tenant-admin"]);

        using var response = await client.PostAsJsonAsync(Path, new { label = PlantedLabel });

        response.StatusCode.Should().Be(HttpStatusCode.Created);
        response.Headers.CacheControl!.NoStore.Should().BeTrue();
        response.Headers.Pragma.ToString().Should().Be("no-cache");
        using var body = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        body.RootElement.GetProperty("clientSecret").GetString().Should().Be(FakeIdentity.Secret);
        CredentialClientId.IsValid(body.RootElement.GetProperty("clientId").GetString()).Should().BeTrue();
        body.RootElement.GetProperty("createdAt").GetDateTimeOffset().Should().BeCloseTo(DateTimeOffset.UtcNow, TimeSpan.FromMinutes(1));
    }

    [Fact]
    public async Task The_secret_and_the_label_are_never_stored_in_Cotejo()
    {
        await using var host = CreateHost(new FakeIdentity());
        using var client = ClientFor(host, roles: ["tenant-admin"]);
        using var response = await client.PostAsJsonAsync(Path, new { label = PlantedLabel });
        response.StatusCode.Should().Be(HttpStatusCode.Created);

        await using var scope = host.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<CotejoDbContext>();
        var rows = await db.Set<OutboxMessage>().AsNoTracking().ToListAsync();

        rows.Should().OnlyContain(r => !r.Payload.Contains(FakeIdentity.Secret) && !r.Payload.Contains(PlantedLabel));
    }

    [Fact]
    public async Task Create_writes_the_requested_and_completed_events_to_the_outbox_with_the_tenant_and_a_traceparent()
    {
        await using var host = CreateHost(new FakeIdentity());
        using var client = ClientFor(host, roles: ["tenant-admin"]);
        using var response = await client.PostAsJsonAsync(Path, new { label = PlantedLabel });
        response.StatusCode.Should().Be(HttpStatusCode.Created);
        using var body = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        var clientId = body.RootElement.GetProperty("clientId").GetString()!;

        await using var scope = host.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<CotejoDbContext>();
        var rows = (await db.Set<OutboxMessage>().AsNoTracking().ToListAsync())
            .Where(r => r.Payload.Contains(clientId)).OrderBy(r => r.CreatedAt).ToList();

        rows.Select(r => r.Type).Should().BeEquivalentTo(
            "tenancy.api-credential-operation-requested.v1",
            "tenancy.api-credential-operation-completed.v1");
        rows.Should().OnlyContain(r => r.TenantId == Guid.Parse(TenantA) && r.TraceParent != null);
        var completed = JsonDocument.Parse(rows.Single(r => r.Type.EndsWith("completed.v1", StringComparison.Ordinal)).Payload).RootElement;
        completed.GetProperty("outcome").GetString().Should().Be("succeeded");
        completed.GetProperty("action").GetString().Should().Be("create");
        completed.GetProperty("actorPrincipalType").GetString().Should().Be("user");
        rows.Should().OnlyContain(r => !r.Payload.Contains(FakeIdentity.Secret) && !r.Payload.Contains(PlantedLabel));
    }

    // ---- AC 4: label

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("bad/label")]
    [InlineData("<b>x</b>")]
    [InlineData("0123456789012345678901234567890123456789012345678901234567890123456789")]
    public async Task An_invalid_label_gives_400_and_never_reaches_the_provider(string label)
    {
        var identity = new FakeIdentity();
        await using var host = CreateHost(identity);
        using var client = ClientFor(host, roles: ["tenant-admin"]);

        using var response = await client.PostAsJsonAsync(Path, new { label });

        await AssertProblemAsync(response, HttpStatusCode.BadRequest, ApiCredentialLabel.InvalidCode);
        identity.CallCount.Should().Be(0);
    }

    [Fact]
    public async Task A_missing_label_gives_400()
    {
        await using var host = CreateHost(new FakeIdentity());
        using var client = ClientFor(host, roles: ["tenant-admin"]);

        using var response = await client.PostAsJsonAsync(Path, new { });

        await AssertProblemAsync(response, HttpStatusCode.BadRequest, ApiCredentialLabel.InvalidCode);
    }

    [Fact]
    public async Task A_label_of_exactly_64_safe_characters_is_accepted()
    {
        await using var host = CreateHost(new FakeIdentity());
        using var client = ClientFor(host, roles: ["tenant-admin"]);

        using var response = await client.PostAsJsonAsync(Path, new { label = new string('a', 60) + "._- " });

        response.StatusCode.Should().Be(HttpStatusCode.Created);
    }

    [Fact]
    public void The_label_is_classified_Personal_wherever_it_is_declared()
    {
        IsPersonal(typeof(CreateApiCredentialRequest), nameof(CreateApiCredentialRequest.Label)).Should().BeTrue();
        IsPersonal(typeof(ApiCredentialResponse), nameof(ApiCredentialResponse.Label)).Should().BeTrue();
        IsPersonal(typeof(CredentialSummary), nameof(CredentialSummary.Label)).Should().BeTrue();
        IsPersonal(typeof(CreateApiCredentialCommand), nameof(CreateApiCredentialCommand.Label)).Should().BeTrue();

        static bool IsPersonal(Type type, string property) =>
            type.GetProperty(property)!.GetCustomAttribute<PersonalAttribute>() is not null;
    }

    // ---- AC 5: list

    [Fact]
    public async Task List_returns_only_the_callers_tenant_and_has_no_secret_field()
    {
        var identity = new FakeIdentity();
        await using var host = CreateHost(identity);
        using var adminA = ClientFor(host, roles: ["tenant-admin"], tenantId: TenantA);
        using var adminB = ClientFor(host, roles: ["tenant-admin"], tenantId: TenantB);
        using var createdA = await adminA.PostAsJsonAsync(Path, new { label = "Label of A" });
        using var createdB1 = await adminB.PostAsJsonAsync(Path, new { label = "Label of B1" });
        using var createdB2 = await adminB.PostAsJsonAsync(Path, new { label = "Label of B2" });

        var listA = await adminA.GetStringAsync(Path);
        var listB = await adminB.GetStringAsync(Path);

        using var docA = JsonDocument.Parse(listA);
        using var docB = JsonDocument.Parse(listB);
        docA.RootElement.EnumerateArray().Select(e => e.GetProperty("label").GetString()).Should().Equal("Label of A");
        docB.RootElement.EnumerateArray().Select(e => e.GetProperty("label").GetString()).Should().BeEquivalentTo("Label of B1", "Label of B2");
        foreach (var item in docA.RootElement.EnumerateArray().Concat(docB.RootElement.EnumerateArray()))
        {
            item.EnumerateObject().Select(p => p.Name).Should().BeEquivalentTo("clientId", "label", "createdAt");
        }

        (listA + listB).Should().NotContainEquivalentOf("secret").And.NotContain(FakeIdentity.Secret);
        listA.Should().NotContain("Label of B");
    }

    // ---- AC 6: limit

    [Fact]
    public async Task The_limit_defaults_to_10()
    {
        await using var host = CreateHost(new FakeIdentity());

        host.Services.GetRequiredService<ApiCredentialLimit>().MaxPerTenant.Should().Be(10);
    }

    [Fact]
    public async Task Reaching_ApiCredentials_MaxPerTenant_gives_409_limit_reached_and_the_limit_is_per_tenant()
    {
        var identity = new FakeIdentity();
        await using var host = CreateHost(identity, maxPerTenant: "2");
        using var adminA = ClientFor(host, roles: ["tenant-admin"], tenantId: TenantA);
        using var adminB = ClientFor(host, roles: ["tenant-admin"], tenantId: TenantB);

        (await adminA.PostAsJsonAsync(Path, new { label = "one" })).StatusCode.Should().Be(HttpStatusCode.Created);
        (await adminA.PostAsJsonAsync(Path, new { label = "two" })).StatusCode.Should().Be(HttpStatusCode.Created);
        using var third = await adminA.PostAsJsonAsync(Path, new { label = "three" });
        using var otherTenant = await adminB.PostAsJsonAsync(Path, new { label = "one" });

        await AssertProblemAsync(third, HttpStatusCode.Conflict, "api_credentials.limit_reached");
        otherTenant.StatusCode.Should().Be(HttpStatusCode.Created);
        identity.For(Guid.Parse(TenantA)).Should().HaveCount(2);
    }

    [Theory]
    [InlineData("0")]
    [InlineData("101")]
    [InlineData("-3")]
    public void An_out_of_range_limit_fails_the_host_at_startup(string value)
    {
        var act = () => CreateHost(new FakeIdentity(), maxPerTenant: value).Services;

        act.Should().Throw<Exception>().Which.ToString().Should().Contain("ApiCredentials:MaxPerTenant");
    }

    // ---- AC 7: Keycloak failures

    [Theory]
    [InlineData("create")]
    [InlineData("list")]
    public async Task Identity_unavailable_gives_503_identity_unavailable_with_Retry_After_and_no_body_leak(string failing)
    {
        var failure = Error.Unavailable("identity.unavailable", "The identity provider is unavailable. " + KeycloakBody);
        var identity = new FakeIdentity
        {
            CreateFailure = failing == "create" ? failure : null,
            ListFailure = failing == "list" ? failure : null,
        };
        await using var host = CreateHost(identity);
        using var client = ClientFor(host, roles: ["tenant-admin"]);

        using var response = failing == "create"
            ? await client.PostAsJsonAsync(Path, new { label = "ERP" })
            : await client.GetAsync(Path);

        await AssertProblemAsync(response, HttpStatusCode.ServiceUnavailable, "identity.unavailable");
        response.Headers.RetryAfter!.Delta.Should().Be(TimeSpan.FromSeconds(30));
    }

    [Fact]
    public async Task An_unexpected_identity_error_gives_500_without_the_Keycloak_body()
    {
        var identity = new FakeIdentity
        {
            CreateFailure = Error.Unexpected("identity.unexpected_response", "Keycloak said " + KeycloakBody),
        };
        await using var host = CreateHost(identity);
        using var client = ClientFor(host, roles: ["tenant-admin"]);

        using var response = await client.PostAsJsonAsync(Path, new { label = "ERP" });

        var text = await AssertProblemAsync(response, HttpStatusCode.InternalServerError, "identity.unexpected_response");
        text.Should().NotContain("keycloak-body-planted").And.NotContain("Keycloak said");
        response.Headers.Contains("Retry-After").Should().BeFalse();
    }

    // ---- AC 8: no transaction during the Keycloak call

    [Fact]
    public async Task No_database_transaction_is_open_while_the_identity_provider_is_called()
    {
        var identity = new FakeIdentity();
        await using var host = CreateHost(identity);
        using var client = ClientFor(host, roles: ["tenant-admin"]);

        using var response = await client.PostAsJsonAsync(Path, new { label = "ERP" });

        response.StatusCode.Should().Be(HttpStatusCode.Created);
        identity.CallCount.Should().BeGreaterThanOrEqualTo(2, "the provider was really called (list, then create)");
        identity.TransactionWasOpenDuringACall.Should().BeFalse();
    }

    // ---- AC 9: OpenAPI

    [Fact]
    public async Task The_OpenAPI_document_shows_the_bearer_scheme_and_marks_the_secret_as_returned_once()
    {
        await using var host = CreateHost(new FakeIdentity());
        using var client = host.CreateAnonymousClient();

        var text = await client.GetStringAsync("/openapi/v1.json");

        using var document = JsonDocument.Parse(text);
        var root = document.RootElement;
        var bearer = root.GetProperty("components").GetProperty("securitySchemes").GetProperty("Bearer");
        bearer.GetProperty("type").GetString().Should().Be("http");
        bearer.GetProperty("scheme").GetString().Should().Be("bearer");
        bearer.GetProperty("bearerFormat").GetString().Should().Be("JWT");
        root.GetProperty("security").EnumerateArray().Should().ContainSingle()
            .Which.TryGetProperty("Bearer", out _).Should().BeTrue();

        var paths = root.GetProperty("paths").GetProperty(Path);
        paths.TryGetProperty("post", out var post).Should().BeTrue();
        paths.TryGetProperty("get", out _).Should().BeTrue();
        post.GetProperty("responses").TryGetProperty("201", out _).Should().BeTrue();
        post.GetProperty("description").GetString().Should().Contain("returned once");

        var created = root.GetProperty("components").GetProperty("schemas").GetProperty("CreatedApiCredentialResponse");
        created.GetProperty("properties").GetProperty("clientSecret").GetProperty("description").GetString()
            .Should().Contain("returned once");
        var listed = root.GetProperty("components").GetProperty("schemas").GetProperty("ApiCredentialResponse");
        listed.GetProperty("properties").EnumerateObject().Select(p => p.Name).Should().NotContain(name => name.Contains("ecret"));
    }

    // ---- helpers

    private WebApplicationFactory<Program> CreateHost(FakeIdentity identity, string? maxPerTenant = null) =>
        api.Factory.WithWebHostBuilder(builder =>
        {
            if (maxPerTenant is not null)
            {
                builder.UseSetting("ApiCredentials:MaxPerTenant", maxPerTenant);
            }

            builder.ConfigureTestServices(services => FakeIdentity.Install(services, identity));
        });

    private static HttpClient ClientFor(
        WebApplicationFactory<Program> host,
        string[] roles,
        string principalType = "user",
        string? tenantId = null,
        string? subject = null)
    {
        var client = host.CreateClient();
        client.DefaultRequestHeaders.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue(
            "Bearer",
            TestTokens.Create(
                subject: subject ?? TestTokens.DefaultSubject,
                tenantId: tenantId ?? TestTokens.DefaultTenantId,
                roles: roles,
                principalType: principalType));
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
