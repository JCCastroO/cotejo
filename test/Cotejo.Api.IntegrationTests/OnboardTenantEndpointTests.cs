using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Cotejo.Api.IntegrationTests.Infrastructure;
using Cotejo.Domain.Results;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using OpenTelemetry.Logs;

namespace Cotejo.Api.IntegrationTests;

/// <summary>
/// Issue #145, ADR-0014 sections 4 to 9: <c>POST /api/v1/platform/tenants</c> through the real pipeline and a real
/// PostgreSQL, with the identity provider replaced by <see cref="FakeTenantAdminProvisioner"/>. The full path against
/// Keycloak and Mailpit is <see cref="OnboardingEndToEndTests"/>.
/// </summary>
[Collection(ApiCollection.Name)]
public sealed class OnboardTenantEndpointTests(ApiFixture api)
{
    private const string Path = "/api/v1/platform/tenants";
    private const string KeyHeader = "Idempotency-Key";

    // ---- AC 1: PlatformAdmin policy

    [Fact]
    public async Task A_tenant_token_gets_403_auth_forbidden_and_the_provider_is_not_called()
    {
        var provisioner = new FakeTenantAdminProvisioner();
        await using var host = CreateHost(provisioner);
        using var client = ClientWith(host, TestTokens.Create(roles: ["tenant-admin"]));

        using var response = await PostAsync(client, Body(), NewKey());

        await AssertProblemAsync(response, HttpStatusCode.Forbidden, "auth.forbidden");
        provisioner.Calls.Should().Be(0);
    }

    [Fact]
    public async Task Without_a_token_the_endpoint_answers_401()
    {
        await using var host = CreateHost(new FakeTenantAdminProvisioner());
        using var client = host.CreateAnonymousClient();

        using var response = await PostAsync(client, Body(), NewKey());

        response.StatusCode.Should().Be(HttpStatusCode.Unauthorized);
    }

    // ---- AC 2: Idempotency-Key

    [Fact]
    public async Task A_missing_Idempotency_Key_gives_400()
    {
        var provisioner = new FakeTenantAdminProvisioner();
        await using var host = CreateHost(provisioner);
        using var client = PlatformClient(host);

        using var response = await PostAsync(client, Body(), key: null);

        await AssertProblemAsync(response, HttpStatusCode.BadRequest, "onboarding.idempotency_key_invalid");
        provisioner.Calls.Should().Be(0);
    }

    [Theory]
    [InlineData(65)]
    [InlineData(0)]
    public async Task An_Idempotency_Key_outside_1_to_64_characters_gives_400(int length)
    {
        await using var host = CreateHost(new FakeTenantAdminProvisioner());
        using var client = PlatformClient(host);

        using var response = await PostAsync(client, Body(), new string('k', length));

        await AssertProblemAsync(response, HttpStatusCode.BadRequest, "onboarding.idempotency_key_invalid");
    }

    [Fact]
    public async Task A_repeated_Idempotency_Key_header_gives_400()
    {
        await using var host = CreateHost(new FakeTenantAdminProvisioner());
        using var client = PlatformClient(host);
        using var request = new HttpRequestMessage(HttpMethod.Post, Path) { Content = Json(Body()) };
        request.Headers.Add(KeyHeader, ["key-one", "key-two"]);

        using var response = await client.SendAsync(request);

        await AssertProblemAsync(response, HttpStatusCode.BadRequest, "onboarding.idempotency_key_invalid");
    }

    [Fact]
    public async Task A_64_character_key_is_accepted()
    {
        await using var host = CreateHost(new FakeTenantAdminProvisioner());
        using var client = PlatformClient(host);

        using var response = await PostAsync(client, Body(), new string('k', 64));

        response.StatusCode.Should().Be(HttpStatusCode.Created);
    }

    // ---- AC 3: 201 and replay

    [Fact]
    public async Task Onboarding_returns_201_with_tenantId_status_adminInvitation_and_no_store_and_no_secret()
    {
        var provisioner = new FakeTenantAdminProvisioner();
        await using var host = CreateHost(provisioner);
        using var client = PlatformClient(host);

        using var response = await PostAsync(client, Body(), NewKey());

        response.StatusCode.Should().Be(HttpStatusCode.Created);
        response.Headers.CacheControl!.NoStore.Should().BeTrue();
        response.Headers.Contains("Idempotent-Replayed").Should().BeFalse();
        var text = await response.Content.ReadAsStringAsync();
        using var body = JsonDocument.Parse(text);
        body.RootElement.EnumerateObject().Select(p => p.Name).Should().BeEquivalentTo("tenantId", "status", "adminInvitation");
        Guid.TryParse(body.RootElement.GetProperty("tenantId").GetString(), out var tenantId).Should().BeTrue();
        tenantId.Should().NotBeEmpty();
        body.RootElement.GetProperty("status").GetString().Should().Be("active");
        body.RootElement.GetProperty("adminInvitation").GetString().Should().Be("sent");
        text.Should().NotContainEquivalentOf("secret").And.NotContainEquivalentOf("password").And.NotContainEquivalentOf("token");
        provisioner.Creates.Should().Be(1);
        provisioner.Invites.Should().Be(1);
    }

    [Fact]
    public async Task A_replay_returns_the_original_201_with_Idempotent_Replayed_and_no_side_effects()
    {
        var provisioner = new FakeTenantAdminProvisioner();
        await using var host = CreateHost(provisioner);
        using var client = PlatformClient(host);
        var key = NewKey();
        var body = Body();
        using var first = await PostAsync(client, body, key);
        var callsAfterFirst = provisioner.Calls;

        using var replay = await PostAsync(client, body, key);

        replay.StatusCode.Should().Be(HttpStatusCode.Created);
        replay.Headers.GetValues("Idempotent-Replayed").Should().ContainSingle().Which.Should().Be("true");
        replay.Headers.CacheControl!.NoStore.Should().BeTrue();
        (await replay.Content.ReadAsStringAsync()).Should().Be(await first.Content.ReadAsStringAsync());
        provisioner.Calls.Should().Be(callsAfterFirst);
    }

    // ---- AC 4: error matrix

    [Fact]
    public async Task The_same_key_with_another_body_gives_409_idempotency_key_reused()
    {
        await using var host = CreateHost(new FakeTenantAdminProvisioner());
        using var client = PlatformClient(host);
        var key = NewKey();
        (await PostAsync(client, Body(), key)).StatusCode.Should().Be(HttpStatusCode.Created);

        using var response = await PostAsync(client, Body(), key);

        await AssertProblemAsync(response, HttpStatusCode.Conflict, "onboarding.idempotency_key_reused");
    }

    [Fact]
    public async Task A_retry_while_the_lease_is_held_gives_409_in_progress()
    {
        var provisioner = new FakeTenantAdminProvisioner
        {
            InviteFailure = Error.Unexpected("identity.unexpected_response", "boom"),
        };
        await using var host = CreateHost(provisioner);
        using var client = PlatformClient(host);
        var key = NewKey();
        var body = Body();
        (await PostAsync(client, body, key)).StatusCode.Should().Be(HttpStatusCode.InternalServerError);

        using var retry = await PostAsync(client, body, key);

        await AssertProblemAsync(retry, HttpStatusCode.Conflict, "onboarding.in_progress");
    }

    [Fact]
    public async Task A_taken_admin_e_mail_gives_409_admin_email_taken()
    {
        var provisioner = new FakeTenantAdminProvisioner
        {
            CreateFailure = Error.Conflict("onboarding.admin_email_taken", "The admin e-mail is already in use."),
        };
        await using var host = CreateHost(provisioner);
        using var client = PlatformClient(host);

        using var response = await PostAsync(client, Body(), NewKey());

        await AssertProblemAsync(response, HttpStatusCode.Conflict, "onboarding.admin_email_taken");
    }

    [Fact]
    public async Task A_taken_CNPJ_gives_409_cnpj_taken_without_echoing_it_or_naming_the_holder()
    {
        var provisioner = new FakeTenantAdminProvisioner();
        await using var host = CreateHost(provisioner);
        using var client = PlatformClient(host);
        var cnpj = NewCnpj();
        (await PostAsync(client, Body(cnpj: cnpj), NewKey())).StatusCode.Should().Be(HttpStatusCode.Created);
        var holderName = "Holder " + Guid.NewGuid().ToString("N");

        using var response = await PostAsync(client, Body(cnpj: Mask(cnpj), legalName: holderName), NewKey());

        var text = await AssertProblemAsync(response, HttpStatusCode.Conflict, "onboarding.cnpj_taken");
        text.Should().NotContain(cnpj).And.NotContain(Mask(cnpj)).And.NotContain(holderName);
        Regex.IsMatch(text, "[0-9a-f]{8}-[0-9a-f]{4}-").Should().BeFalse("no tenant id may appear in the problem");
    }

    [Fact]
    public async Task Identity_unavailable_gives_503_with_Retry_After()
    {
        var provisioner = new FakeTenantAdminProvisioner
        {
            CreateFailure = Error.Unavailable("identity.unavailable", "The identity provider is unavailable."),
        };
        await using var host = CreateHost(provisioner);
        using var client = PlatformClient(host);

        using var response = await PostAsync(client, Body(), NewKey());

        await AssertProblemAsync(response, HttpStatusCode.ServiceUnavailable, "identity.unavailable");
        response.Headers.RetryAfter!.Delta.Should().Be(TimeSpan.FromSeconds(30));
    }

    // ---- body validation (architect criteria)

    [Theory]
    [InlineData("tenantId")]
    [InlineData("status")]
    [InlineData("extra")]
    public async Task An_unknown_member_including_a_tenant_id_gives_400_and_nothing_is_called(string member)
    {
        var provisioner = new FakeTenantAdminProvisioner();
        await using var host = CreateHost(provisioner);
        using var client = PlatformClient(host);
        var json = Body().Replace("}", $",\"{member}\":\"{Guid.NewGuid()}\"}}", StringComparison.Ordinal);

        using var response = await PostAsync(client, json, NewKey());

        await AssertProblemAsync(response, HttpStatusCode.BadRequest, "onboarding.body_invalid");
        provisioner.Calls.Should().Be(0);
    }

    [Theory]
    [InlineData("not json")]
    [InlineData("null")]
    [InlineData("")]
    public async Task A_malformed_or_empty_body_gives_400(string json)
    {
        await using var host = CreateHost(new FakeTenantAdminProvisioner());
        using var client = PlatformClient(host);

        using var response = await PostAsync(client, json, NewKey());

        await AssertProblemAsync(response, HttpStatusCode.BadRequest, "onboarding.body_invalid");
    }

    [Fact]
    public async Task A_query_string_gives_400()
    {
        await using var host = CreateHost(new FakeTenantAdminProvisioner());
        using var client = PlatformClient(host);

        using var response = await PostAsync(client, Body(), NewKey(), query: "?tenantId=" + Guid.NewGuid());

        await AssertProblemAsync(response, HttpStatusCode.BadRequest, "onboarding.parameter_not_allowed");
    }

    public static TheoryData<string, string, string> InvalidFields => new()
    {
        { "legalName", "", "tenancy.legal_name_invalid" },
        { "legalName", new string('n', 201), "tenancy.legal_name_invalid" },
        { "cnpj", "11.222.333/0001-80", "tenancy.cnpj_invalid" },
        { "cnpj", "123", "tenancy.cnpj_invalid" },
        { "adminEmail", "not-an-email", "onboarding.admin_email_invalid" },
        { "adminEmail", "a@b.test" + new string('x', 250), "onboarding.admin_email_invalid" },
        { "adminFirstName", "", "onboarding.admin_name_invalid" },
        { "adminFirstName", new string('f', 101), "onboarding.admin_name_invalid" },
        { "adminLastName", new string('l', 101), "onboarding.admin_name_invalid" },
    };

    [Theory]
    [MemberData(nameof(InvalidFields))]
    public async Task An_invalid_field_gives_400(string field, string value, string code)
    {
        var provisioner = new FakeTenantAdminProvisioner();
        await using var host = CreateHost(provisioner);
        using var client = PlatformClient(host);
        var fields = new Dictionary<string, string>
        {
            ["legalName"] = "Empresa " + Guid.NewGuid().ToString("N"),
            ["cnpj"] = NewCnpj(),
            ["adminEmail"] = $"admin-{Guid.NewGuid():N}@example.test",
            ["adminFirstName"] = "Ada",
            ["adminLastName"] = "Admin",
        };
        fields[field] = value;

        using var response = await PostAsync(client, JsonSerializer.Serialize(fields), NewKey());

        var text = await AssertProblemAsync(response, HttpStatusCode.BadRequest, code);
        text.Should().NotContain(value.Length > 3 ? value : "\u0000");
        provisioner.Calls.Should().Be(0);
    }

    [Fact]
    public async Task A_masked_CNPJ_and_a_254_character_e_mail_are_accepted()
    {
        await using var host = CreateHost(new FakeTenantAdminProvisioner());
        using var client = PlatformClient(host);
        var local = new string('a', 64);
        var email = local + "@" + new string('d', 63) + "." + new string('e', 63) + "." + new string('f', 61);
        email.Length.Should().Be(254);

        using var response = await PostAsync(client, Body(cnpj: Mask(NewCnpj()), email: email), NewKey());

        response.StatusCode.Should().Be(HttpStatusCode.Created);
    }

    // ---- AC 5: the tenant id only in the body

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task The_tenant_id_never_reaches_logs_or_the_failure_problem(bool providerFails)
    {
        var logs = new List<LogRecord>();
        var provisioner = new FakeTenantAdminProvisioner
        {
            InviteFailure = providerFails ? Error.Unavailable("identity.unavailable", "down") : null,
        };
        await using var host = CreateHost(provisioner, logs);
        using var client = PlatformClient(host);
        var key = NewKey();

        using var response = await PostAsync(client, Body(), key);
        string? tenantId = null;
        if (!providerFails)
        {
            using var body = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
            tenantId = body.RootElement.GetProperty("tenantId").GetString();
            using var replay = await PostAsync(client, Body(), key);
        }
        else
        {
            // The tenant id of the Pending request is read back from the database, then must be absent everywhere.
            tenantId = await PendingTenantIdAsync(host);
            (await response.Content.ReadAsStringAsync()).Should().NotContain(tenantId);
        }

        Describe(logs).Should().NotContain(tenantId!);
    }

    // ---- AC 7: OpenAPI

    [Fact]
    public async Task The_OpenAPI_document_marks_the_endpoint_platform_only_and_documents_the_CNPJ_and_the_409_codes()
    {
        await using var host = CreateHost(new FakeTenantAdminProvisioner());
        using var client = host.CreateAnonymousClient();

        using var document = JsonDocument.Parse(await client.GetStringAsync("/openapi/v1.json"));
        var post = document.RootElement.GetProperty("paths").GetProperty(Path).GetProperty("post");

        post.GetProperty("x-platform-only").GetBoolean().Should().BeTrue();
        post.GetProperty("tags").EnumerateArray().Select(t => t.GetString()).Should().Contain("Platform");
        var description = post.GetProperty("description").GetString()!;
        description.Should().Contain("Platform-only").And.Contain("alphanumeric CNPJ")
            .And.Contain("onboarding.idempotency_key_reused").And.Contain("onboarding.in_progress")
            .And.Contain("onboarding.cnpj_taken").And.Contain("onboarding.admin_email_taken");
        var header = post.GetProperty("parameters").EnumerateArray()
            .Single(p => p.GetProperty("name").GetString() == "Idempotency-Key");
        header.GetProperty("in").GetString().Should().Be("header");
        header.GetProperty("required").GetBoolean().Should().BeTrue();
        var responses = post.GetProperty("responses");
        foreach (var status in new[] { "201", "400", "401", "403", "409", "503" })
        {
            responses.TryGetProperty(status, out _).Should().BeTrue(status);
        }

        responses.GetProperty("201").GetProperty("headers").TryGetProperty("Idempotent-Replayed", out _).Should().BeTrue();
        var cnpj = document.RootElement.GetProperty("components").GetProperty("schemas").GetProperty("OnboardTenantRequest")
            .GetProperty("properties").GetProperty("cnpj").GetProperty("description").GetString();
        cnpj.Should().Contain("alphanumeric CNPJ").And.Contain("IN 2.229/2024");
    }

    // ---- helpers

    private static string NewKey() => "key-" + Guid.NewGuid().ToString("N");

    private static string Body(string? cnpj = null, string? legalName = null, string? email = null) =>
        JsonSerializer.Serialize(new Dictionary<string, string>
        {
            ["legalName"] = legalName ?? "Empresa " + Guid.NewGuid().ToString("N"),
            ["cnpj"] = cnpj ?? NewCnpj(),
            ["adminEmail"] = email ?? $"admin-{Guid.NewGuid():N}@example.test",
            ["adminFirstName"] = "Ada",
            ["adminLastName"] = "Admin",
        });

    private static string Mask(string cnpj) =>
        $"{cnpj[..2]}.{cnpj[2..5]}.{cnpj[5..8]}/{cnpj[8..12]}-{cnpj[12..]}";

    /// <summary>A valid alphanumeric CNPJ with a random root, so tests sharing the database never collide.</summary>
    private static string NewCnpj()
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

    private static StringContent Json(string json) => new(json, Encoding.UTF8, "application/json");

    private static Task<HttpResponseMessage> PostAsync(HttpClient client, string json, string? key, string query = "")
    {
        var request = new HttpRequestMessage(HttpMethod.Post, Path + query) { Content = Json(json) };
        if (key is not null)
        {
            request.Headers.Add(KeyHeader, key);
        }

        return client.SendAsync(request);
    }

    private WebApplicationFactory<Program> CreateHost(FakeTenantAdminProvisioner provisioner, List<LogRecord>? logs = null) =>
        api.Factory.WithWebHostBuilder(builder =>
            builder.ConfigureTestServices(services =>
            {
                FakeTenantAdminProvisioner.Install(services, provisioner);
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

    private static async Task<string> PendingTenantIdAsync(WebApplicationFactory<Program> host)
    {
        using var scope = host.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<Cotejo.Data.CotejoDbContext>();
        var connection = db.Database.GetDbConnection();
        await connection.OpenAsync();
        await using var command = connection.CreateCommand();
        command.CommandText = "select tenant_id from tenancy.onboarding_requests where status = 'Pending' order by created_at desc limit 1";
        return (await command.ExecuteScalarAsync())!.ToString()!;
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

                record.ForEachScope(
                    static (scope, builder) =>
                    {
                        foreach (var item in scope)
                        {
                            builder.Append(item.Key).Append('=').Append(item.Value).Append('\n');
                        }
                    },
                    text);
            }
        }

        return text.ToString();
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
