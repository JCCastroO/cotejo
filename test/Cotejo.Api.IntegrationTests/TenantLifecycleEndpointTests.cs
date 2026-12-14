using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using Cotejo.Api.IntegrationTests.Infrastructure;
using Cotejo.Application.Tenancy.Resolution;
using Cotejo.Application.Abstractions.MultiTenancy;
using Cotejo.Domain.Results;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using OpenTelemetry.Logs;

namespace Cotejo.Api.IntegrationTests;

/// <summary>
/// Issue #146, ADR-0014 sections 5, 7, 8, 10 and 11: list, suspend, reactivate, abandon a pending onboarding and resend the
/// invite, through the real pipeline and a real PostgreSQL, with the identity provider replaced by
/// <see cref="FakeTenantAdminProvisioner"/>.
/// </summary>
[Collection(ApiCollection.Name)]
public sealed class TenantLifecycleEndpointTests(ApiFixture api)
{
    private const string Tenants = "/api/v1/platform/tenants";

    // ---- AC 1: PlatformAdmin only

    [Theory]
    [InlineData("GET", "")]
    [InlineData("POST", "/suspend")]
    [InlineData("POST", "/reactivate")]
    [InlineData("POST", "/abandon-onboarding")]
    [InlineData("POST", "/resend-invite")]
    public async Task A_tenant_token_gets_403_auth_forbidden_and_an_anonymous_call_gets_401(string method, string suffix)
    {
        var provisioner = new FakeTenantAdminProvisioner();
        await using var host = CreateHost(provisioner);
        var path = suffix.Length == 0 ? Tenants : $"{Tenants}/{Guid.NewGuid()}{suffix}";

        using var tenant = ClientWith(host, TestTokens.Create(roles: ["tenant-admin"]));
        using var forbidden = await tenant.SendAsync(new HttpRequestMessage(new HttpMethod(method), path));
        using var anonymous = host.CreateAnonymousClient();
        using var unauthorized = await anonymous.SendAsync(new HttpRequestMessage(new HttpMethod(method), path));

        forbidden.StatusCode.Should().Be(HttpStatusCode.Forbidden);
        JsonDocument.Parse(await forbidden.Content.ReadAsStringAsync()).RootElement.GetProperty("code").GetString()
            .Should().Be("auth.forbidden");
        unauthorized.StatusCode.Should().Be(HttpStatusCode.Unauthorized);
        provisioner.Calls.Should().Be(0);
        provisioner.Deletes.Should().Be(0);
    }

    // ---- AC 1: list (paged), shows status, CNPJ never in logs

    [Fact]
    public async Task The_list_is_paged_shows_the_status_and_never_logs_the_CNPJ_or_legal_name()
    {
        var logs = new List<LogRecord>();
        var provisioner = new FakeTenantAdminProvisioner();
        await using var host = CreateHost(provisioner, logs);
        using var client = PlatformClient(host);
        var (activeId, activeCnpj, activeName) = await OnboardAsync(client);
        provisioner.InviteFailure = Error.Unavailable("identity.unavailable", "down");
        var (_, pendingCnpj, _) = await OnboardAsync(client);
        var pendingId = await PendingTenantIdAsync(host, pendingCnpj);
        await SuspendAsync(client, activeId);

        var page = await FindAsync(client, activeId);
        var pending = await FindAsync(client, pendingId);

        page.GetProperty("status").GetString().Should().Be("suspended");
        page.GetProperty("cnpj").GetString().Should().Be(activeCnpj);
        page.GetProperty("legalName").GetString().Should().Be(activeName);
        pending.GetProperty("status").GetString().Should().Be("pending");
        pending.GetProperty("activatedAt").ValueKind.Should().Be(JsonValueKind.Null);

        using var paged = await client.GetAsync($"{Tenants}?page=1&pageSize=1");
        paged.StatusCode.Should().Be(HttpStatusCode.OK);
        using var body = JsonDocument.Parse(await paged.Content.ReadAsStringAsync());
        body.RootElement.GetProperty("items").GetArrayLength().Should().Be(1);
        (body.RootElement.GetProperty("page").GetInt32(), body.RootElement.GetProperty("pageSize").GetInt32()).Should().Be((1, 1));
        body.RootElement.GetProperty("totalCount").GetInt32().Should().BeGreaterThanOrEqualTo(2);

        var described = Describe(logs);
        described.Should().NotContain(activeCnpj).And.NotContain(pendingCnpj).And.NotContain(activeName);
    }

    [Theory]
    [InlineData("?page=0", "tenants.page_invalid")]
    [InlineData("?pageSize=201", "tenants.page_invalid")]
    [InlineData("?pageSize=x", "tenants.page_invalid")]
    [InlineData("?tenantId=1", "tenants.parameter_not_allowed")]
    public async Task A_bad_page_or_an_unknown_query_on_the_list_gives_400(string query, string code)
    {
        await using var host = CreateHost(new FakeTenantAdminProvisioner());
        using var client = PlatformClient(host);

        using var response = await client.GetAsync(Tenants + query);

        await AssertProblemAsync(response, HttpStatusCode.BadRequest, code);
    }

    // ---- AC 1 and 3: suspend and reactivate, with audit events

    [Fact]
    public async Task Suspend_and_reactivate_change_the_status_return_204_and_write_requested_and_completed_events()
    {
        await using var host = CreateHost(new FakeTenantAdminProvisioner());
        using var client = PlatformClient(host);
        var (id, _, _) = await OnboardAsync(client);

        using var suspended = await client.PostAsync($"{Tenants}/{id}/suspend", null);
        using var again = await client.PostAsync($"{Tenants}/{id}/suspend", null);
        var afterSuspend = (await FindAsync(client, id)).GetProperty("status").GetString();
        using var reactivated = await client.PostAsync($"{Tenants}/{id}/reactivate", null);
        var afterReactivate = (await FindAsync(client, id)).GetProperty("status").GetString();

        suspended.StatusCode.Should().Be(HttpStatusCode.NoContent);
        await AssertProblemAsync(again, HttpStatusCode.Conflict, "tenancy.tenant_invalid_transition");
        reactivated.StatusCode.Should().Be(HttpStatusCode.NoContent);
        (afterSuspend, afterReactivate).Should().Be(("suspended", "active"));

        var events = await OutboxAsync(host, id);
        events.Where(e => e.Type == "tenancy.tenant-operation-requested.v1").Select(e => e.Json.GetProperty("action").GetString())
            .Should().Equal("suspend", "suspend", "reactivate");
        var completed = events.Where(e => e.Type == "tenancy.tenant-operation-completed.v1").Select(e => e.Json).ToList();
        completed.Select(e => e.GetProperty("outcome").GetString()).Should().Equal("succeeded", "rejected", "succeeded");
        completed[0].GetProperty("actorPrincipalType").GetString().Should().Be("platform");
        completed[0].GetProperty("actorClientId").GetString().Should().Be(TestTokens.BackOfficeClientId);
    }

    [Fact]
    public async Task Unknown_and_malformed_tenant_ids_give_404_and_400()
    {
        await using var host = CreateHost(new FakeTenantAdminProvisioner());
        using var client = PlatformClient(host);

        using var unknown = await client.PostAsync($"{Tenants}/{Guid.NewGuid()}/suspend", null);
        using var malformed = await client.PostAsync($"{Tenants}/not-a-guid/suspend", null);
        using var withQuery = await client.PostAsync($"{Tenants}/{Guid.NewGuid()}/suspend?x=1", null);

        await AssertProblemAsync(unknown, HttpStatusCode.NotFound, "tenants.not_found");
        await AssertProblemAsync(malformed, HttpStatusCode.BadRequest, "tenants.id_invalid");
        await AssertProblemAsync(withQuery, HttpStatusCode.BadRequest, "tenants.parameter_not_allowed");
    }

    // ---- AC 4: a suspended tenant's tokens are rejected within the #136 cache TTL

    [Fact]
    public async Task A_suspended_tenants_tokens_are_rejected_within_the_active_tenant_cache_TTL_and_work_again_after_reactivation()
    {
        var clock = new MovableClock();
        var provisioner = new FakeTenantAdminProvisioner();
        await using var host = api.Factory.WithWebHostBuilder(builder => builder.ConfigureTestServices(services =>
        {
            FakeTenantAdminProvisioner.Install(services, provisioner);
            PrincipalEndpointsStartupFilter.AddServices(services);
            services.RemoveAll<ITenantResolver>();
            services.AddScoped<ITenantResolver, ActiveTenantResolver>();
            services.RemoveAll<TimeProvider>();
            services.AddSingleton<TimeProvider>(clock);
        }));
        using var platform = PlatformClient(host);
        var (id, _, _) = await OnboardAsync(platform);
        using var tenant = ClientWith(host, TestTokens.Create(tenantId: id.ToString("D")));

        (await tenant.GetAsync(PrincipalEndpointsStartupFilter.TenantActorPath)).StatusCode.Should().Be(HttpStatusCode.OK);

        (await platform.PostAsync($"{Tenants}/{id}/suspend", null)).StatusCode.Should().Be(HttpStatusCode.NoContent);
        clock.Advance(TenantStatusCache.ActiveTtl + TimeSpan.FromSeconds(1));

        using var rejected = await tenant.GetAsync(PrincipalEndpointsStartupFilter.TenantActorPath);
        await AssertProblemAsync(rejected, HttpStatusCode.Forbidden, "auth.tenant_inactive");

        (await platform.PostAsync($"{Tenants}/{id}/reactivate", null)).StatusCode.Should().Be(HttpStatusCode.NoContent);
        clock.Advance(TenantStatusCache.InactiveTtl + TimeSpan.FromSeconds(1));

        (await tenant.GetAsync(PrincipalEndpointsStartupFilter.TenantActorPath)).StatusCode.Should().Be(HttpStatusCode.OK);
    }

    // ---- AC 2: abandon a pending onboarding

    [Fact]
    public async Task Abandoning_a_pending_onboarding_deletes_the_user_rejects_the_request_removes_the_tenant_and_frees_the_CNPJ()
    {
        var clock = new MovableClock();
        var provisioner = new FakeTenantAdminProvisioner { InviteFailure = Error.Unavailable("identity.unavailable", "down") };
        await using var host = CreateHost(provisioner, clock: clock);
        using var client = PlatformClient(host);
        var cnpj = OnboardingBodies.NewCnpj();
        var key = "key-" + Guid.NewGuid().ToString("N");
        var body = OnboardingBodies.Body(cnpj: cnpj);
        using var failed = await PostOnboardingAsync(client, body, key);
        failed.StatusCode.Should().Be(HttpStatusCode.ServiceUnavailable);
        var id = await PendingTenantIdAsync(host, cnpj);

        // The lease of the failed attempt still runs: the abandon must wait, like a resumed onboarding would.
        using var busy = await client.PostAsync($"{Tenants}/{id}/abandon-onboarding", null);
        await AssertProblemAsync(busy, HttpStatusCode.Conflict, "tenants.onboarding_in_progress");
        clock.Advance(TimeSpan.FromSeconds(61));

        using var abandoned = await client.PostAsync($"{Tenants}/{id}/abandon-onboarding", null);

        abandoned.StatusCode.Should().Be(HttpStatusCode.NoContent);
        provisioner.Deletes.Should().Be(1);
        (await ScalarAsync(host, $"select count(*) from tenancy.tenants where id = '{id}'")).Should().Be("0");
        (await ScalarAsync(host, $"select status || ':' || last_error_code from tenancy.onboarding_requests where tenant_id = '{id}'"))
            .Should().Be("Rejected:onboarding.abandoned");
        var events = await OutboxAsync(host, id);
        events.Where(e => e.Type.StartsWith("tenancy.tenant-operation-", StringComparison.Ordinal)).Select(e => e.Type)
            .Should().Contain(["tenancy.tenant-operation-requested.v1", "tenancy.tenant-operation-completed.v1"]);

        // The key replays the rejection, and the CNPJ can onboard again.
        using var replay = await PostOnboardingAsync(client, body, key);
        await AssertProblemAsync(replay, HttpStatusCode.Conflict, "onboarding.abandoned");
        provisioner.InviteFailure = null;
        using var again = await PostOnboardingAsync(client, OnboardingBodies.Body(cnpj: cnpj), "key-" + Guid.NewGuid().ToString("N"));
        again.StatusCode.Should().Be(HttpStatusCode.Created);
    }

    [Fact]
    public async Task Abandoning_an_active_tenant_is_409_and_deletes_nothing()
    {
        var provisioner = new FakeTenantAdminProvisioner();
        await using var host = CreateHost(provisioner);
        using var client = PlatformClient(host);
        var (id, _, _) = await OnboardAsync(client);

        using var response = await client.PostAsync($"{Tenants}/{id}/abandon-onboarding", null);

        await AssertProblemAsync(response, HttpStatusCode.Conflict, "tenants.not_pending");
        provisioner.Deletes.Should().Be(0);
        (await FindAsync(client, id)).GetProperty("status").GetString().Should().Be("active");
    }

    [Fact]
    public async Task A_provider_outage_while_abandoning_is_503_and_keeps_the_tenant()
    {
        var clock = new MovableClock();
        var provisioner = new FakeTenantAdminProvisioner { InviteFailure = Error.Unavailable("identity.unavailable", "down") };
        await using var host = CreateHost(provisioner, clock: clock);
        using var client = PlatformClient(host);
        var cnpj = OnboardingBodies.NewCnpj();
        (await PostOnboardingAsync(client, OnboardingBodies.Body(cnpj: cnpj), "key-" + Guid.NewGuid().ToString("N"))).Dispose();
        var id = await PendingTenantIdAsync(host, cnpj);
        clock.Advance(TimeSpan.FromSeconds(61));
        provisioner.DeleteFailure = Error.Unavailable("identity.unavailable", "down");

        using var response = await client.PostAsync($"{Tenants}/{id}/abandon-onboarding", null);

        await AssertProblemAsync(response, HttpStatusCode.ServiceUnavailable, "identity.unavailable");
        (await FindAsync(client, id)).GetProperty("status").GetString().Should().Be("pending");
    }

    // ---- Architect: resend invite

    [Fact]
    public async Task Resend_invite_sends_a_new_invite_while_the_admin_has_not_verified_and_stops_once_verified()
    {
        var provisioner = new FakeTenantAdminProvisioner();
        await using var host = CreateHost(provisioner);
        using var client = PlatformClient(host);
        var (id, _, _) = await OnboardAsync(client);
        provisioner.Invites.Should().Be(1);

        using var resent = await client.PostAsync($"{Tenants}/{id}/resend-invite", null);
        provisioner.EmailVerified = true;
        using var verified = await client.PostAsync($"{Tenants}/{id}/resend-invite", null);

        resent.StatusCode.Should().Be(HttpStatusCode.NoContent);
        provisioner.Invites.Should().Be(2);
        await AssertProblemAsync(verified, HttpStatusCode.Conflict, "tenants.admin_already_verified");
        provisioner.Invites.Should().Be(2);
        var events = await OutboxAsync(host, id);
        events.Count(e => e.Type == "tenancy.tenant-operation-requested.v1" && e.Json.GetProperty("action").GetString() == "resend-invite")
            .Should().Be(2);
    }

    [Fact]
    public async Task Resend_invite_for_a_pending_onboarding_after_the_lease_expired_sends_it()
    {
        var clock = new MovableClock();
        var provisioner = new FakeTenantAdminProvisioner { InviteFailure = Error.Unavailable("identity.unavailable", "down") };
        await using var host = CreateHost(provisioner, clock: clock);
        using var client = PlatformClient(host);
        var cnpj = OnboardingBodies.NewCnpj();
        (await PostOnboardingAsync(client, OnboardingBodies.Body(cnpj: cnpj), "key-" + Guid.NewGuid().ToString("N"))).Dispose();
        var id = await PendingTenantIdAsync(host, cnpj);
        provisioner.InviteFailure = null;

        using var busy = await client.PostAsync($"{Tenants}/{id}/resend-invite", null);
        clock.Advance(TimeSpan.FromSeconds(61));
        using var resent = await client.PostAsync($"{Tenants}/{id}/resend-invite", null);

        await AssertProblemAsync(busy, HttpStatusCode.Conflict, "tenants.onboarding_in_progress");
        resent.StatusCode.Should().Be(HttpStatusCode.NoContent);
        provisioner.Invites.Should().Be(2, "the failed attempt of the onboarding plus the resend");
    }

    // ---- OpenAPI

    [Fact]
    public async Task The_OpenAPI_document_marks_every_lifecycle_operation_platform_only()
    {
        await using var host = CreateHost(new FakeTenantAdminProvisioner());
        using var client = host.CreateAnonymousClient();

        using var document = JsonDocument.Parse(await client.GetStringAsync("/openapi/v1.json"));
        var paths = document.RootElement.GetProperty("paths");

        paths.GetProperty(Tenants).GetProperty("get").GetProperty("x-platform-only").GetBoolean().Should().BeTrue();
        foreach (var action in new[] { "suspend", "reactivate", "abandon-onboarding", "resend-invite" })
        {
            var post = paths.GetProperty($"{Tenants}/{{id}}/{action}").GetProperty("post");
            post.GetProperty("x-platform-only").GetBoolean().Should().BeTrue(action);
            post.GetProperty("responses").TryGetProperty("409", out _).Should().BeTrue(action);
        }
    }

    // ---- helpers

    private WebApplicationFactory<Program> CreateHost(
        FakeTenantAdminProvisioner provisioner, List<LogRecord>? logs = null, MovableClock? clock = null) =>
        api.Factory.WithWebHostBuilder(builder =>
            builder.ConfigureTestServices(services =>
            {
                FakeTenantAdminProvisioner.Install(services, provisioner);
                if (clock is not null)
                {
                    services.RemoveAll<TimeProvider>();
                    services.AddSingleton<TimeProvider>(clock);
                }

                if (logs is not null)
                {
                    services.Configure<OpenTelemetryLoggerOptions>(o => o.AddInMemoryExporter(logs));
                }
            }));

    private static HttpClient PlatformClient(WebApplicationFactory<Program> host) => ClientWith(host, TestTokens.CreatePlatform());

    private static HttpClient ClientWith(WebApplicationFactory<Program> host, string token)
    {
        var client = host.CreateClient();
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);
        return client;
    }

    private static Task<HttpResponseMessage> PostOnboardingAsync(HttpClient client, string json, string key)
    {
        var request = new HttpRequestMessage(HttpMethod.Post, Tenants)
        {
            Content = new StringContent(json, Encoding.UTF8, "application/json"),
        };
        request.Headers.Add("Idempotency-Key", key);
        return client.SendAsync(request);
    }

    private static async Task<(Guid Id, string Cnpj, string LegalName)> OnboardAsync(HttpClient client)
    {
        var cnpj = OnboardingBodies.NewCnpj();
        var name = "Empresa " + Guid.NewGuid().ToString("N");
        using var response = await PostOnboardingAsync(
            client, OnboardingBodies.Body(cnpj: cnpj, legalName: name), "key-" + Guid.NewGuid().ToString("N"));
        if (response.StatusCode != HttpStatusCode.Created)
        {
            return (Guid.Empty, cnpj, name);
        }

        using var body = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        return (body.RootElement.GetProperty("tenantId").GetGuid(), cnpj, name);
    }

    private static async Task SuspendAsync(HttpClient client, Guid id)
    {
        using var response = await client.PostAsync($"{Tenants}/{id}/suspend", null);
        response.StatusCode.Should().Be(HttpStatusCode.NoContent);
    }

    // Walks the pages until the tenant is found, so other tests' tenants in the shared database do not matter.
    private static async Task<JsonElement> FindAsync(HttpClient client, Guid id)
    {
        for (var page = 1; ; page++)
        {
            using var response = await client.GetAsync($"{Tenants}?page={page}&pageSize=200");
            response.StatusCode.Should().Be(HttpStatusCode.OK);
            using var body = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
            var items = body.RootElement.GetProperty("items");
            foreach (var item in items.EnumerateArray())
            {
                if (item.GetProperty("id").GetGuid() == id)
                {
                    return item.Clone();
                }
            }

            items.GetArrayLength().Should().BeGreaterThan(0, "the tenant must be in the list");
        }
    }

    private static async Task<Guid> PendingTenantIdAsync(WebApplicationFactory<Program> host, string cnpj) =>
        Guid.Parse(await ScalarAsync(host, $"select id from tenancy.tenants where cnpj = '{cnpj}'"));

    private static async Task<string> ScalarAsync(WebApplicationFactory<Program> host, string sql)
    {
        using var scope = host.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<Cotejo.Data.CotejoDbContext>();
        var connection = db.Database.GetDbConnection();
        await connection.OpenAsync();
        await using var command = connection.CreateCommand();
        command.CommandText = sql;
        return (await command.ExecuteScalarAsync())!.ToString()!;
    }

    private static async Task<List<(string Type, JsonElement Json)>> OutboxAsync(WebApplicationFactory<Program> host, Guid tenantId)
    {
        var events = new List<(string, JsonElement)>();
        using var scope = host.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<Cotejo.Data.CotejoDbContext>();
        var connection = db.Database.GetDbConnection();
        await connection.OpenAsync();
        await using var command = connection.CreateCommand();
        command.CommandText = $"select type, payload::text from messaging.outbox_messages where tenant_id = '{tenantId}' order by created_at, id";
        await using var reader = await command.ExecuteReaderAsync();
        while (await reader.ReadAsync())
        {
            using var document = JsonDocument.Parse(reader.GetString(1));
            events.Add((reader.GetString(0), document.RootElement.Clone()));
        }

        return events;
    }

    private static string Describe(List<LogRecord> logs)
    {
        var text = new StringBuilder();
        lock (logs)
        {
            foreach (var record in logs)
            {
                text.Append(record.CategoryName).Append(' ').Append(record.Body).Append(' ').Append(record.FormattedMessage).Append('\n');
                text.Append(record.Exception).Append('\n');
                foreach (var attribute in record.Attributes ?? [])
                {
                    text.Append(attribute.Key).Append('=').Append(attribute.Value).Append('\n');
                }
            }
        }

        return text.ToString();
    }

    private static async Task AssertProblemAsync(HttpResponseMessage response, HttpStatusCode status, string code)
    {
        response.StatusCode.Should().Be(status);
        response.Content.Headers.ContentType?.MediaType.Should().Be("application/problem+json");
        JsonDocument.Parse(await response.Content.ReadAsStringAsync()).RootElement.GetProperty("code").GetString().Should().Be(code);
    }

    private sealed class MovableClock : TimeProvider
    {
        private DateTimeOffset _now = DateTimeOffset.UtcNow;

        public override DateTimeOffset GetUtcNow() => _now;

        public void Advance(TimeSpan by) => _now += by;
    }
}

/// <summary>Request bodies and valid random alphanumeric CNPJs, so tests sharing the database never collide.</summary>
internal static class OnboardingBodies
{
    public static string Body(string? cnpj = null, string? legalName = null) =>
        JsonSerializer.Serialize(new Dictionary<string, string>
        {
            ["legalName"] = legalName ?? "Empresa " + Guid.NewGuid().ToString("N"),
            ["cnpj"] = cnpj ?? NewCnpj(),
            ["adminEmail"] = $"admin-{Guid.NewGuid():N}@example.test",
            ["adminFirstName"] = "Ada",
            ["adminLastName"] = "Admin",
        });

    public static string NewCnpj()
    {
        const string alphabet = "0123456789ABCDEFGHIJKLMNOPQRSTUVWXYZ";
        var root = new StringBuilder();
        for (var i = 0; i < 12; i++)
        {
            root.Append(alphabet[Random.Shared.Next(alphabet.Length)]);
        }

        root[0] = 'T'; // never all the same character
        var first = Digit(root.ToString(), [5, 4, 3, 2, 9, 8, 7, 6, 5, 4, 3, 2]);
        var withFirst = root.Append(first).ToString();
        var second = Digit(withFirst, [6, 5, 4, 3, 2, 9, 8, 7, 6, 5, 4, 3, 2]);
        return withFirst + second;

        static int Digit(string characters, int[] weights)
        {
            var sum = characters.Select((c, i) => (c - '0') * weights[i]).Sum();
            var remainder = sum % 11;
            return remainder < 2 ? 0 : 11 - remainder;
        }
    }
}
