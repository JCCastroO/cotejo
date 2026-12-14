using System.Net;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Cotejo.Application.Tenancy;
using Cotejo.Domain.Results;
using Microsoft.Extensions.DependencyInjection;
using Polly.Timeout;

namespace Cotejo.Identity.UnitTests;

/// <summary>Create and list of <see cref="ITenantClientManager"/> over a scripted Admin API (ADR-0013 section 4).</summary>
public class TenantClientManagerTests
{
    private static readonly Guid TenantA = Guid.Parse("00000000-5eed-0000-0000-000000000001");
    private static readonly Guid TenantB = Guid.Parse("00000000-5eed-0000-0000-000000000002");
    private const string Secret = "PLANTED-CLIENT-SECRET-41ab";
    private const string InternalId = "7b0f3c9e-0000-4000-8000-000000000001";

    private static string NewClientId() => CredentialClientId.Generate();

    private static ITenantClientManager Manager(IdentityHarness harness) =>
        harness.Services.GetRequiredService<ITenantClientManager>();

    private static HttpResponseMessage Json(HttpStatusCode status, string json) =>
        new(status) { Content = new StringContent(json, Encoding.UTF8, "application/json") };

    private static string SecretBody() => $$"""{"type":"secret","value":"{{Secret}}"}""";

    private static HttpResponseMessage Created() => new(HttpStatusCode.Created)
    {
        Headers = { Location = new Uri($"http://keycloak.test/admin/realms/cotejo/clients/{InternalId}") },
    };

    private static bool IsSecretRead(HttpRequestMessage request) =>
        request.Method == HttpMethod.Get && request.RequestUri!.AbsolutePath.EndsWith("/client-secret", StringComparison.Ordinal);

    private static bool IsLookup(HttpRequestMessage request) =>
        request.Method == HttpMethod.Get && !IsSecretRead(request);

    private static string MapperJson(Guid tenant) =>
        $$$"""{"protocolMapper":"oidc-hardcoded-claim-mapper","config":{"claim.name":"tenant_id","claim.value":"{{{tenant}}}"}}""";

    private static string ClientJson(string clientId, string name, string? managed, params string[] mappers) =>
        $$$"""
        {"id":"{{{InternalId}}}","clientId":"{{{clientId}}}","name":"{{{name}}}",
         "attributes":{{{(managed is null ? "{}" : $$"""{"cotejo.managed":"{{managed}}","cotejo.created_at":"2026-12-07T10:00:00.0000000Z"}""")}}},
         "protocolMappers":[{{{string.Join(',', mappers)}}}]}
        """;

    private static string OwnedClientJson(string clientId, Guid tenant, string name = "ERP", string managed = "true", string prefixOverride = "") =>
        ClientJson(prefixOverride.Length > 0 ? prefixOverride : clientId, name, managed, MapperJson(tenant));

    private static async Task<JsonObject> BodyOf(HttpRequestMessage request) =>
        JsonNode.Parse(await request.Content!.ReadAsStringAsync())!.AsObject();

    [Fact]
    public async Task Create_is_one_post_with_the_full_representation_followed_by_a_secret_read()
    {
        JsonObject? posted = null;
        using var harness = new IdentityHarness(request =>
        {
            if (request.Method == HttpMethod.Post)
            {
                posted = BodyOf(request).GetAwaiter().GetResult();
                return Created();
            }

            return IsSecretRead(request) ? Json(HttpStatusCode.OK, SecretBody()) : new HttpResponseMessage(HttpStatusCode.NotFound);
        });
        var clientId = NewClientId();

        var result = await Manager(harness).CreateAsync(TenantA, clientId, "  ERP integration  ", CancellationToken.None);

        result.IsSuccess.Should().BeTrue();
        result.Value.ClientId.Should().Be(clientId);
        result.Value.Secret.Reveal().Should().Be(Secret);
        result.Value.CreatedAt.Should().Be(harness.Time.GetUtcNow());
        harness.Handler.AdminCalls(HttpMethod.Post).Should().Be(1);
        harness.Handler.Calls.Where(call => call.Path.StartsWith("/admin/", StringComparison.Ordinal)).Select(call => call.Method)
            .Should().Equal(HttpMethod.Post, HttpMethod.Get);
        harness.Handler.Calls.Last().Path.Should().Be($"/admin/realms/cotejo/clients/{InternalId}/client-secret");

        posted.Should().NotBeNull();
        posted!["clientId"]!.GetValue<string>().Should().Be(clientId);
        posted["name"]!.GetValue<string>().Should().Be("ERP integration");
        posted["publicClient"]!.GetValue<bool>().Should().BeFalse();
        posted["serviceAccountsEnabled"]!.GetValue<bool>().Should().BeTrue();
        posted["standardFlowEnabled"]!.GetValue<bool>().Should().BeFalse();
        posted["implicitFlowEnabled"]!.GetValue<bool>().Should().BeFalse();
        posted["directAccessGrantsEnabled"]!.GetValue<bool>().Should().BeFalse();
        posted["attributes"]!["cotejo.managed"]!.GetValue<string>().Should().Be("true");
        posted["attributes"]!["access.token.lifespan"]!.GetValue<string>().Should().Be("300");

        var mappers = posted["protocolMappers"]!.AsArray().Select(node => node!.AsObject()).ToList();
        string ClaimValue(string claim) => mappers
            .Single(mapper => mapper["config"]!["claim.name"]?.GetValue<string>() == claim)["config"]!["claim.value"]!.GetValue<string>();
        ClaimValue("tenant_id").Should().Be(TenantA.ToString());
        ClaimValue("principal_type").Should().Be("service");
        mappers.Should().Contain(mapper => mapper["protocolMapper"]!.GetValue<string>() == "oidc-audience-mapper"
            && mapper["config"]!["included.client.audience"]!.GetValue<string>() == "cotejo-api");
        mappers.Should().Contain(mapper => mapper["protocolMapper"]!.GetValue<string>() == "oidc-hardcoded-role-mapper"
            && mapper["config"]!["role"]!.GetValue<string>() == "cotejo-api.integration");
    }

    [Fact]
    public void The_secret_masks_ToString_everywhere_it_is_held()
    {
        var secret = new ClientSecret(Secret);
        var issued = new IssuedCredential("cotejo-int-x", secret, DateTimeOffset.UnixEpoch);

        secret.ToString().Should().Be(ClientSecret.Mask).And.NotContain(Secret);
        $"{secret}".Should().NotContain(Secret);
        issued.ToString().Should().NotContain(Secret);
        secret.Reveal().Should().Be(Secret);
    }

    public static TheoryData<string> UnknownOutcomes => new("connection", "timeout", "503", "502");

    [Theory]
    [MemberData(nameof(UnknownOutcomes))]
    public async Task Create_with_an_unknown_outcome_looks_the_pre_generated_id_up_and_continues_when_it_exists(string outcome)
    {
        var clientId = NewClientId();
        using var harness = new IdentityHarness(request =>
        {
            if (request.Method == HttpMethod.Post)
            {
                return outcome switch
                {
                    "connection" => throw new HttpRequestException("connection reset"),
                    "timeout" => throw new TimeoutRejectedException(TimeSpan.FromSeconds(10)),
                    "503" => new HttpResponseMessage(HttpStatusCode.ServiceUnavailable),
                    _ => new HttpResponseMessage(HttpStatusCode.BadGateway),
                };
            }

            return IsSecretRead(request)
                ? Json(HttpStatusCode.OK, SecretBody())
                : Json(HttpStatusCode.OK, $"[{OwnedClientJson(clientId, TenantA)}]");
        });

        var result = await Manager(harness).CreateAsync(TenantA, clientId, "ERP", CancellationToken.None);

        result.IsSuccess.Should().BeTrue();
        result.Value.Secret.Reveal().Should().Be(Secret);
        harness.Handler.AdminCalls(HttpMethod.Post).Should().Be(1, "create is never re-sent");
        harness.Handler.Calls.Should().Contain(call => call.Method == HttpMethod.Get && call.Path == "/admin/realms/cotejo/clients");
    }

    [Fact]
    public async Task Create_with_an_unknown_outcome_and_no_such_client_is_Unavailable()
    {
        using var harness = new IdentityHarness(request => request.Method == HttpMethod.Post
            ? throw new HttpRequestException("connection reset")
            : Json(HttpStatusCode.OK, "[]"));

        var result = await Manager(harness).CreateAsync(TenantA, NewClientId(), "ERP", CancellationToken.None);

        result.IsFailure.Should().BeTrue();
        result.Error.Kind.Should().Be(ErrorKind.Unavailable);
        harness.Handler.AdminCalls(HttpMethod.Post).Should().Be(1);
    }

    [Fact]
    public async Task Create_whose_lookup_also_fails_is_Unavailable_and_does_not_throw()
    {
        using var harness = new IdentityHarness(_ => throw new HttpRequestException("down"));

        var result = await Manager(harness).CreateAsync(TenantA, NewClientId(), "ERP", CancellationToken.None);

        result.Error.Kind.Should().Be(ErrorKind.Unavailable);
    }

    [Fact]
    public async Task Create_of_an_existing_client_id_is_Conflict()
    {
        using var harness = new IdentityHarness(_ => new HttpResponseMessage(HttpStatusCode.Conflict));

        var result = await Manager(harness).CreateAsync(TenantA, NewClientId(), "ERP", CancellationToken.None);

        result.Error.Kind.Should().Be(ErrorKind.Conflict);
        harness.Handler.AdminCalls(HttpMethod.Get).Should().Be(0);
    }

    [Theory]
    [InlineData(HttpStatusCode.BadRequest)]
    [InlineData(HttpStatusCode.Forbidden)]
    public async Task Create_refused_with_an_unexpected_4xx_is_Unexpected_and_hides_the_body(HttpStatusCode status)
    {
        using var harness = new IdentityHarness(_ => Json(status, """{"errorMessage":"keycloak-internal-detail"}"""));

        var result = await Manager(harness).CreateAsync(TenantA, NewClientId(), "ERP", CancellationToken.None);

        result.Error.Kind.Should().Be(ErrorKind.Unexpected);
        result.Error.Message.Should().NotContain("keycloak-internal-detail");
    }

    [Fact]
    public async Task Create_whose_secret_read_finds_no_client_is_NotFound()
    {
        using var harness = new IdentityHarness(request => request.Method == HttpMethod.Post
            ? Created()
            : new HttpResponseMessage(HttpStatusCode.NotFound));

        var result = await Manager(harness).CreateAsync(TenantA, NewClientId(), "ERP", CancellationToken.None);

        result.Error.Kind.Should().Be(ErrorKind.NotFound);
    }

    [Fact]
    public async Task Create_whose_secret_read_fails_with_5xx_is_Unavailable()
    {
        using var harness = new IdentityHarness(request => request.Method == HttpMethod.Post
            ? Created()
            : new HttpResponseMessage(HttpStatusCode.InternalServerError));

        var result = await Manager(harness).CreateAsync(TenantA, NewClientId(), "ERP", CancellationToken.None);

        result.Error.Kind.Should().Be(ErrorKind.Unavailable);
    }

    [Fact]
    public async Task Create_with_an_unusable_secret_body_is_Unexpected()
    {
        using var harness = new IdentityHarness(request => request.Method == HttpMethod.Post
            ? Created()
            : Json(HttpStatusCode.OK, "not json"));

        var result = await Manager(harness).CreateAsync(TenantA, NewClientId(), "ERP", CancellationToken.None);

        result.Error.Kind.Should().Be(ErrorKind.Unexpected);
    }

    [Theory]
    [InlineData(500, ErrorKind.Unavailable)]
    [InlineData(401, ErrorKind.Unexpected)]
    public async Task A_failing_provisioner_token_request_is_a_result_not_an_exception(int tokenStatus, ErrorKind kind)
    {
        using var harness = new IdentityHarness();
        harness.Handler.TokenStatus = tokenStatus;

        var create = await Manager(harness).CreateAsync(TenantA, NewClientId(), "ERP", CancellationToken.None);
        var list = await Manager(harness).ListAsync(TenantA, CancellationToken.None);

        create.Error.Kind.Should().Be(kind);
        list.Error.Kind.Should().Be(kind);
    }

    [Fact]
    public async Task Create_rejects_a_malformed_client_id_or_empty_label_without_calling_Keycloak()
    {
        using var harness = new IdentityHarness();

        var badId = await Manager(harness).CreateAsync(TenantA, "cotejo-api", "ERP", CancellationToken.None);
        var badLabel = await Manager(harness).CreateAsync(TenantA, NewClientId(), "  ", CancellationToken.None);

        badId.Error.Kind.Should().Be(ErrorKind.Validation);
        badLabel.Error.Kind.Should().Be(ErrorKind.Validation);
        harness.Handler.Calls.Should().BeEmpty();
    }

    [Fact]
    public async Task Caller_cancellation_is_not_turned_into_a_Keycloak_failure()
    {
        using var harness = new IdentityHarness();
        using var cancelled = new CancellationTokenSource();
        await cancelled.CancelAsync();

        var act = () => Manager(harness).ListAsync(TenantA, cancelled.Token);

        await act.Should().ThrowAsync<OperationCanceledException>();
    }

    [Fact]
    public async Task List_keeps_only_clients_that_pass_the_ownership_rule_and_maps_them_to_summaries()
    {
        var mine = NewClientId();
        var json = "[" + string.Join(',',
            OwnedClientJson(mine, TenantA, "My ERP"),
            OwnedClientJson(NewClientId(), TenantB),
            OwnedClientJson(NewClientId(), TenantA, managed: "false"),
            OwnedClientJson(NewClientId(), TenantA, prefixOverride: "other-client"),
            ClientJson(NewClientId(), "no attributes", null, MapperJson(TenantA)),
            ClientJson(NewClientId(), "no tenant mapper", "true"),
            ClientJson(NewClientId(), "two tenants", "true", MapperJson(TenantA), MapperJson(TenantB))) + "]";
        using var harness = new IdentityHarness(_ => Json(HttpStatusCode.OK, json));

        var result = await Manager(harness).ListAsync(TenantA, CancellationToken.None);

        result.IsSuccess.Should().BeTrue();
        result.Value.Should().ContainSingle().Which.Should().Be(
            new CredentialSummary(mine, "My ERP", DateTimeOffset.Parse("2026-12-07T10:00:00Z")));
        harness.Handler.Calls.Should().Contain(call => call.Path == "/admin/realms/cotejo/clients");
    }

    [Fact]
    public async Task List_asks_for_the_prefix_and_pages_until_a_short_page()
    {
        var queries = new List<string>();
        using var harness = new IdentityHarness(request =>
        {
            queries.Add(request.RequestUri!.Query);
            var page = request.RequestUri.Query.Contains("first=0", StringComparison.Ordinal)
                ? string.Join(',', Enumerable.Range(0, 100).Select(_ => OwnedClientJson(NewClientId(), TenantA)))
                : OwnedClientJson(NewClientId(), TenantA);
            return Json(HttpStatusCode.OK, $"[{page}]");
        });

        var result = await Manager(harness).ListAsync(TenantA, CancellationToken.None);

        result.Value.Should().HaveCount(101);
        queries.Should().HaveCount(2);
        queries[0].Should().Contain("clientId=cotejo-int-").And.Contain("search=true").And.Contain("first=0").And.Contain("max=100");
        queries[1].Should().Contain("first=100");
    }

    [Theory]
    [InlineData(503, ErrorKind.Unavailable)]
    [InlineData(403, ErrorKind.Unexpected)]
    public async Task List_failures_are_results(int status, ErrorKind kind)
    {
        using var harness = new IdentityHarness(_ => new HttpResponseMessage((HttpStatusCode)status));

        var result = await Manager(harness).ListAsync(TenantA, CancellationToken.None);

        result.Error.Kind.Should().Be(kind);
    }

    [Fact]
    public async Task List_with_an_unusable_body_is_Unexpected_and_with_a_connection_failure_is_Unavailable()
    {
        using var broken = new IdentityHarness(_ => Json(HttpStatusCode.OK, "{not a list"));
        using var down = new IdentityHarness(_ => throw new HttpRequestException("down"));

        (await Manager(broken).ListAsync(TenantA, CancellationToken.None)).Error.Kind.Should().Be(ErrorKind.Unexpected);
        (await Manager(down).ListAsync(TenantA, CancellationToken.None)).Error.Kind.Should().Be(ErrorKind.Unavailable);
    }

    private static bool IsAdminMutation(HttpRequestMessage request) =>
        request.Method != HttpMethod.Get && request.RequestUri!.AbsolutePath.StartsWith("/admin/", StringComparison.Ordinal);

    [Fact]
    public async Task Rotate_resolves_ownership_then_posts_once_to_the_client_secret_and_returns_the_new_secret()
    {
        var clientId = NewClientId();
        using var harness = new IdentityHarness(request => request.Method == HttpMethod.Post
            ? Json(HttpStatusCode.OK, SecretBody())
            : Json(HttpStatusCode.OK, $"[{OwnedClientJson(clientId, TenantA)}]"));

        var result = await Manager(harness).RotateAsync(TenantA, clientId, CancellationToken.None);

        result.IsSuccess.Should().BeTrue();
        result.Value.ClientId.Should().Be(clientId);
        result.Value.Secret.Reveal().Should().Be(Secret);
        result.Value.RotatedAt.Should().Be(harness.Time.GetUtcNow());
        result.Value.ToString().Should().NotContain(Secret);
        harness.Handler.Calls.Where(call => call.Path.StartsWith("/admin/", StringComparison.Ordinal))
            .Select(call => (call.Method, call.Path)).Should().Equal(
                (HttpMethod.Get, "/admin/realms/cotejo/clients"),
                (HttpMethod.Post, $"/admin/realms/cotejo/clients/{InternalId}/client-secret"));
    }

    [Fact]
    public async Task Revoke_resolves_ownership_then_deletes_the_client_by_its_internal_id()
    {
        var clientId = NewClientId();
        using var harness = new IdentityHarness(request => request.Method == HttpMethod.Delete
            ? new HttpResponseMessage(HttpStatusCode.NoContent)
            : Json(HttpStatusCode.OK, $"[{OwnedClientJson(clientId, TenantA)}]"));

        var result = await Manager(harness).RevokeAsync(TenantA, clientId, CancellationToken.None);

        result.IsSuccess.Should().BeTrue();
        harness.Handler.Calls.Where(call => call.Path.StartsWith("/admin/", StringComparison.Ordinal))
            .Select(call => (call.Method, call.Path)).Should().Equal(
                (HttpMethod.Get, "/admin/realms/cotejo/clients"),
                (HttpMethod.Delete, $"/admin/realms/cotejo/clients/{InternalId}"));
    }

    public static TheoryData<string> PlatformClientIds => new("cotejo-api", "cotejo-provisioner", "cotejo-web", "cotejo-dev");

    [Theory]
    [MemberData(nameof(PlatformClientIds))]
    public async Task Rotate_and_revoke_of_a_platform_client_are_NotFound_before_any_Keycloak_call(string platformClient)
    {
        using var harness = new IdentityHarness();

        var rotate = await Manager(harness).RotateAsync(TenantA, platformClient, CancellationToken.None);
        var revoke = await Manager(harness).RevokeAsync(TenantA, platformClient, CancellationToken.None);

        rotate.Error.Kind.Should().Be(ErrorKind.NotFound);
        revoke.Error.Kind.Should().Be(ErrorKind.NotFound);
        harness.Handler.Calls.Should().BeEmpty();
    }

    [Theory]
    [MemberData(nameof(PlatformClientIds))]
    public async Task A_platform_client_that_Keycloak_returns_is_still_NotFound_and_never_mutated(string platformClient)
    {
        // Even a well-formed prefix is not enough: a client without the ownership markers is not the tenant's.
        using var harness = new IdentityHarness(request =>
            Json(HttpStatusCode.OK, $"[{ClientJson(platformClient, "platform", "true", MapperJson(TenantA))}]"));

        var rotate = await Manager(harness).RotateAsync(TenantA, platformClient, CancellationToken.None);
        var revoke = await Manager(harness).RevokeAsync(TenantA, platformClient, CancellationToken.None);

        rotate.Error.Kind.Should().Be(ErrorKind.NotFound);
        revoke.Error.Kind.Should().Be(ErrorKind.NotFound);
        harness.Handler.AdminCalls(HttpMethod.Post).Should().Be(0);
        harness.Handler.AdminCalls(HttpMethod.Delete).Should().Be(0);
    }

    public static TheoryData<string> NotOwnedShapes => new("other-tenant", "unmanaged", "no-mapper", "two-tenants", "absent");

    [Theory]
    [MemberData(nameof(NotOwnedShapes))]
    public async Task Rotate_and_revoke_of_a_client_the_tenant_does_not_own_are_NotFound_with_no_mutating_call(string shape)
    {
        var clientId = NewClientId();
        var json = shape switch
        {
            "other-tenant" => OwnedClientJson(clientId, TenantB),
            "unmanaged" => OwnedClientJson(clientId, TenantA, managed: "false"),
            "no-mapper" => ClientJson(clientId, "x", "true"),
            "two-tenants" => ClientJson(clientId, "x", "true", MapperJson(TenantA), MapperJson(TenantB)),
            _ => string.Empty,
        };
        using var harness = new IdentityHarness(request =>
            IsAdminMutation(request) ? throw new InvalidOperationException("mutated") : Json(HttpStatusCode.OK, $"[{json}]"));

        var rotate = await Manager(harness).RotateAsync(TenantA, clientId, CancellationToken.None);
        var revoke = await Manager(harness).RevokeAsync(TenantA, clientId, CancellationToken.None);

        rotate.Error.Kind.Should().Be(ErrorKind.NotFound);
        revoke.Error.Kind.Should().Be(ErrorKind.NotFound);
        rotate.Error.Message.Should().Be(revoke.Error.Message, "the answer must not reveal why the client is not owned");
        harness.Handler.AdminCalls(HttpMethod.Post).Should().Be(0);
        harness.Handler.AdminCalls(HttpMethod.Delete).Should().Be(0);
    }

    [Fact]
    public async Task Rotate_and_revoke_reject_an_empty_tenant_without_calling_Keycloak()
    {
        using var harness = new IdentityHarness();

        (await Manager(harness).RotateAsync(Guid.Empty, NewClientId(), CancellationToken.None)).Error.Kind.Should().Be(ErrorKind.Validation);
        (await Manager(harness).RevokeAsync(Guid.Empty, NewClientId(), CancellationToken.None)).Error.Kind.Should().Be(ErrorKind.Validation);
        harness.Handler.Calls.Should().BeEmpty();
    }

    [Theory]
    [InlineData(503, ErrorKind.Unavailable)]
    [InlineData(403, ErrorKind.Unexpected)]
    public async Task Rotate_and_revoke_failures_at_the_mutating_call_are_results(int status, ErrorKind kind)
    {
        var clientId = NewClientId();
        using var harness = new IdentityHarness(request => IsAdminMutation(request)
            ? Json((HttpStatusCode)status, """{"errorMessage":"keycloak-internal-detail"}""")
            : Json(HttpStatusCode.OK, $"[{OwnedClientJson(clientId, TenantA)}]"));

        var rotate = await Manager(harness).RotateAsync(TenantA, clientId, CancellationToken.None);
        var revoke = await Manager(harness).RevokeAsync(TenantA, clientId, CancellationToken.None);

        rotate.Error.Kind.Should().Be(kind);
        revoke.Error.Kind.Should().Be(kind);
        rotate.Error.Message.Should().NotContain("keycloak-internal-detail");
        revoke.Error.Message.Should().NotContain("keycloak-internal-detail");
    }

    [Fact]
    public async Task Rotate_and_revoke_of_a_client_that_vanished_after_the_ownership_check_are_NotFound()
    {
        var clientId = NewClientId();
        using var harness = new IdentityHarness(request => IsAdminMutation(request)
            ? new HttpResponseMessage(HttpStatusCode.NotFound)
            : Json(HttpStatusCode.OK, $"[{OwnedClientJson(clientId, TenantA)}]"));

        (await Manager(harness).RotateAsync(TenantA, clientId, CancellationToken.None)).Error.Kind.Should().Be(ErrorKind.NotFound);
        (await Manager(harness).RevokeAsync(TenantA, clientId, CancellationToken.None)).Error.Kind.Should().Be(ErrorKind.NotFound);
    }

    [Fact]
    public async Task Rotate_failures_during_resolution_and_with_an_unusable_secret_are_results()
    {
        var clientId = NewClientId();
        using var down = new IdentityHarness(_ => throw new HttpRequestException("down"));
        using var broken = new IdentityHarness(request => request.Method == HttpMethod.Post
            ? Json(HttpStatusCode.OK, "not json")
            : Json(HttpStatusCode.OK, $"[{OwnedClientJson(clientId, TenantA)}]"));
        using var garbled = new IdentityHarness(_ => Json(HttpStatusCode.OK, "{not a list"));

        (await Manager(down).RotateAsync(TenantA, clientId, CancellationToken.None)).Error.Kind.Should().Be(ErrorKind.Unavailable);
        (await Manager(down).RevokeAsync(TenantA, clientId, CancellationToken.None)).Error.Kind.Should().Be(ErrorKind.Unavailable);
        (await Manager(broken).RotateAsync(TenantA, clientId, CancellationToken.None)).Error.Kind.Should().Be(ErrorKind.Unexpected);
        (await Manager(garbled).RevokeAsync(TenantA, clientId, CancellationToken.None)).Error.Kind.Should().Be(ErrorKind.Unexpected);
    }

    [Fact]
    public async Task Rotate_and_revoke_never_log_or_return_a_secret_or_a_Keycloak_body()
    {
        // The planted secret appears in every response body (resolve, rotate, delete) and in a refused token.
        var clientId = NewClientId();
        var echo = $"echo {Secret} {IdentityHarness.Secret} {IdentityHarness.Token}";
        var mutations = new Queue<HttpResponseMessage>(
        [
            Json(HttpStatusCode.OK, SecretBody()),
            Json(HttpStatusCode.InternalServerError, echo),
            Json(HttpStatusCode.BadRequest, echo),
            Json(HttpStatusCode.Forbidden, echo),
        ]);
        using var harness = new IdentityHarness(request => request.Method == HttpMethod.Get
            ? Json(HttpStatusCode.OK, $"[{OwnedClientJson(clientId, TenantA)}]")
            : mutations.Dequeue());

        var results = new List<Result>
        {
            await Manager(harness).RotateAsync(TenantA, clientId, CancellationToken.None),
            await Manager(harness).RotateAsync(TenantA, clientId, CancellationToken.None),
            await Manager(harness).RevokeAsync(TenantA, clientId, CancellationToken.None),
            await Manager(harness).RevokeAsync(TenantA, clientId, CancellationToken.None),
        };

        var errorText = string.Join('\n', results.Where(result => result.IsFailure).Select(result => $"{result.Error.Code} {result.Error.Message}"));
        errorText.Should().NotContain(Secret).And.NotContain(IdentityHarness.Secret).And.NotContain(IdentityHarness.Token).And.NotContain("echo");

        var records = harness.Logs.GetSnapshot();
        records.Should().NotBeEmpty();
        records.Select(record => string.Join(
            '\n',
            record.Message,
            record.Exception?.ToString(),
            string.Join(';', record.StructuredState?.Select(pair => $"{pair.Key}={pair.Value}") ?? []),
            string.Join(';', record.Scopes.Select(scope => scope?.ToString()))))
            .Should().NotContain(text => text.Contains(Secret, StringComparison.Ordinal)
                || text.Contains(IdentityHarness.Secret, StringComparison.Ordinal)
                || text.Contains(IdentityHarness.Token, StringComparison.Ordinal)
                || text.Contains("PLANTED", StringComparison.Ordinal));

        // The first rotate succeeded; its Result carries the secret only inside the masked value object.
        results[0].IsSuccess.Should().BeTrue();
        ((Result<RotatedCredential>)results[0]).Value.ToString().Should().NotContain(Secret);
    }

    [Fact]
    public void The_port_exposes_no_Keycloak_or_HTTP_type()
    {
        var types = typeof(ITenantClientManager).GetMethods()
            .SelectMany(method => method.GetParameters().Select(parameter => parameter.ParameterType).Append(method.ReturnType))
            .SelectMany(Flatten)
            .Distinct()
            .ToList();

        types.Should().NotBeEmpty();
        types.Should().OnlyContain(type => type.Namespace!.StartsWith("System", StringComparison.Ordinal)
            || type.Namespace.StartsWith("Cotejo.Application", StringComparison.Ordinal)
            || type.Namespace.StartsWith("Cotejo.Domain", StringComparison.Ordinal));
        types.Should().NotContain(type => type.Namespace!.StartsWith("System.Net", StringComparison.Ordinal));

        static IEnumerable<Type> Flatten(Type type) =>
            type.IsGenericType ? type.GetGenericArguments().SelectMany(Flatten).Append(type.GetGenericTypeDefinition()) : [type];
    }

    [Theory]
    [InlineData("00000000-5eed-0000-0000-000000000001")]
    [InlineData("00000000-5eed-0000-0000-000000000002")]
    public void A_back_office_client_is_owned_by_no_tenant_even_with_a_tenant_mapper_and_the_managed_attribute(string tenant)
    {
        // ADR-0014 section 1: the provisioner never sees or changes cotejo-backoffice-* clients. The ownership rule
        // (ADR-0011 A7) needs the cotejo-int- prefix, so the name alone excludes them, whatever else they carry.
        var plain = new Cotejo.Identity.Tenancy.KeycloakClientRepresentation { ClientId = "cotejo-backoffice-dev" };
        var disguised = new Cotejo.Identity.Tenancy.KeycloakClientRepresentation
        {
            ClientId = "cotejo-backoffice-dev",
            Attributes = new Dictionary<string, string> { ["cotejo.managed"] = "true" },
            ProtocolMappers =
            [
                new Cotejo.Identity.Tenancy.KeycloakProtocolMapperRepresentation
                {
                    ProtocolMapper = "oidc-hardcoded-claim-mapper",
                    Config = new Dictionary<string, string> { ["claim.name"] = "tenant_id", ["claim.value"] = tenant },
                },
            ],
        };

        Cotejo.Identity.Tenancy.KeycloakTenantClientManager.IsOwnedBy(plain, Guid.Parse(tenant)).Should().BeFalse();
        Cotejo.Identity.Tenancy.KeycloakTenantClientManager.IsOwnedBy(disguised, Guid.Parse(tenant)).Should().BeFalse();
    }

    [Fact]
    public void Generated_client_ids_have_the_prefix_and_26_base32_characters_and_are_unique()
    {
        var ids = Enumerable.Range(0, 50).Select(_ => CredentialClientId.Generate()).ToList();

        ids.Should().OnlyContain(id => System.Text.RegularExpressions.Regex.IsMatch(id, "^cotejo-int-[a-z2-7]{26}$"));
        ids.Should().OnlyHaveUniqueItems();
        CredentialClientId.IsValid(ids[0]).Should().BeTrue();
        CredentialClientId.IsValid("cotejo-int-devseed-a").Should().BeFalse();
        CredentialClientId.IsValid(null).Should().BeFalse();
    }
}
