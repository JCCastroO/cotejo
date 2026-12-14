using System.Net;
using System.Text;
using System.Text.Json.Nodes;
using Cotejo.Application.Tenancy.Onboarding;
using Cotejo.Domain.Results;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Testing;

namespace Cotejo.Identity.UnitTests;

/// <summary>ADR-0014 sections 5 to 7: the tenant admin adapter over a scripted Keycloak Admin API.</summary>
public class TenantAdminProvisionerTests
{
    private const string UserId = "7b0f3c9e-0000-4000-8000-0000000000aa";
    private const string Email = "Planted.Admin@Planted-Company.test";
    private const string FirstName = "PlantedFirst";
    private const string LastName = "PlantedLast";
    private const string Password = "PLANTED-PASSWORD-9d2f";
    private static readonly Guid TenantId = Guid.Parse("01930000-0000-7000-8000-000000000001");
    private static readonly Guid OnboardingId = Guid.Parse("01930000-0000-7000-8000-0000000000bb");
    private static readonly Guid OtherOnboardingId = Guid.Parse("01930000-0000-7000-8000-0000000000cc");

    private static readonly TenantAdminRequest Request = new(TenantId, OnboardingId, Email, FirstName, LastName);

    private static ITenantAdminProvisioner Provisioner(IdentityHarness harness) =>
        harness.Services.GetRequiredService<ITenantAdminProvisioner>();

    private static HttpResponseMessage Json(HttpStatusCode status, string json) =>
        new(status) { Content = new StringContent(json, Encoding.UTF8, "application/json") };

    private static string UserJson(Guid? onboardingId, Guid? tenantId = null) => $$$"""
        {"id":"{{{UserId}}}","username":"planted.admin@planted-company.test","email":"planted.admin@planted-company.test",
         "attributes":{"tenant_id":["{{{tenantId ?? TenantId}}}"],"cotejo.onboarding_id":["{{{onboardingId}}}"]}}
        """;

    private static HttpResponseMessage Created() => new(HttpStatusCode.Created)
    {
        Headers = { Location = new Uri($"http://keycloak.test/admin/realms/cotejo/users/{UserId}") },
    };

    private sealed class Script
    {
        public List<(HttpMethod Method, string Target, string Body)> Requests { get; } = [];

        public Func<HttpRequestMessage, string, HttpResponseMessage?>? Override { get; init; }

        public HttpResponseMessage Handle(HttpRequestMessage request)
        {
            var body = request.Content?.ReadAsStringAsync().GetAwaiter().GetResult() ?? string.Empty;
            var target = request.RequestUri!.PathAndQuery;
            lock (Requests)
            {
                Requests.Add((request.Method, target, body));
            }

            return Override?.Invoke(request, target) ?? new HttpResponseMessage(HttpStatusCode.NotImplemented);
        }

        public int Count(HttpMethod method, string contains) =>
            Requests.Count(item => item.Method == method && item.Target.Contains(contains, StringComparison.Ordinal));
    }

    // Create ------------------------------------------------------------------------------------------------

    [Fact]
    public async Task Create_sets_tenant_id_onboarding_id_email_and_required_actions_and_calls_as_the_onboarding_client()
    {
        var script = new Script { Override = (_, _) => Created() };
        using var harness = new IdentityHarness(script.Handle);

        var result = await Provisioner(harness).CreateOrAdoptAsync(Request, CancellationToken.None);

        result.IsSuccess.Should().BeTrue();
        result.Value.UserId.Should().Be(UserId);
        result.Value.TenantId.Should().Be(TenantId);
        result.Value.OnboardingId.Should().Be(OnboardingId);

        var (method, target, body) = script.Requests.Single();
        method.Should().Be(HttpMethod.Post);
        target.Should().Be("/admin/realms/cotejo/users");
        var user = JsonNode.Parse(body)!;
        user["username"]!.GetValue<string>().Should().Be("planted.admin@planted-company.test");
        user["email"]!.GetValue<string>().Should().Be("planted.admin@planted-company.test");
        user["firstName"]!.GetValue<string>().Should().Be(FirstName);
        user["lastName"]!.GetValue<string>().Should().Be(LastName);
        user["enabled"]!.GetValue<bool>().Should().BeTrue();
        user["emailVerified"]!.GetValue<bool>().Should().BeFalse();
        user["requiredActions"]!.AsArray().Select(node => node!.GetValue<string>())
            .Should().BeEquivalentTo("UPDATE_PASSWORD", "VERIFY_EMAIL");
        user["attributes"]!["tenant_id"]![0]!.GetValue<string>().Should().Be(TenantId.ToString());
        user["attributes"]!["cotejo.onboarding_id"]![0]!.GetValue<string>().Should().Be(OnboardingId.ToString());
        user["credentials"].Should().BeNull("no password ever passes through Cotejo");

        var form = harness.Handler.TokenForms.Should().ContainSingle().Subject;
        form.Should().Contain("client_id=cotejo-onboarding").And.Contain($"client_secret={IdentityHarness.OnboardingSecret}");
        harness.Handler.Calls.Single(call => call.Path.StartsWith("/admin/", StringComparison.Ordinal))
            .Authorization.Should().Be($"Bearer {IdentityHarness.Token}");
    }

    [Fact]
    public async Task Create_on_409_adopts_the_user_when_the_onboarding_id_matches()
    {
        var script = new Script
        {
            Override = (request, target) =>
                request.Method == HttpMethod.Post ? new HttpResponseMessage(HttpStatusCode.Conflict)
                : target.Contains("username=", StringComparison.Ordinal) ? Json(HttpStatusCode.OK, $"[{UserJson(OnboardingId)}]")
                : null,
        };
        using var harness = new IdentityHarness(script.Handle);

        var result = await Provisioner(harness).CreateOrAdoptAsync(Request, CancellationToken.None);

        result.IsSuccess.Should().BeTrue();
        result.Value.UserId.Should().Be(UserId);
        script.Requests.Should().OnlyContain(item => item.Method == HttpMethod.Post || item.Method == HttpMethod.Get,
            "an adopted user is never written");
        script.Count(HttpMethod.Post, "/users").Should().Be(1);
    }

    [Theory]
    [InlineData("other-onboarding")]
    [InlineData("no-onboarding")]
    [InlineData("other-tenant")]
    public async Task Create_on_409_returns_the_email_taken_error_when_the_user_is_not_ours_and_changes_nothing(string scenario)
    {
        var existing = scenario switch
        {
            "other-onboarding" => UserJson(OtherOnboardingId),
            "other-tenant" => UserJson(OnboardingId, Guid.Parse("01930000-0000-7000-8000-0000000000dd")),
            _ => $$"""{"id":"{{UserId}}","username":"planted.admin@planted-company.test","email":"planted.admin@planted-company.test"}""",
        };
        var script = new Script
        {
            Override = (request, target) =>
                request.Method == HttpMethod.Post ? new HttpResponseMessage(HttpStatusCode.Conflict)
                : target.Contains("username=", StringComparison.Ordinal) ? Json(HttpStatusCode.OK, $"[{existing}]")
                : null,
        };
        using var harness = new IdentityHarness(script.Handle);

        var result = await Provisioner(harness).CreateOrAdoptAsync(Request, CancellationToken.None);

        result.IsFailure.Should().BeTrue();
        result.Error.Kind.Should().Be(ErrorKind.Conflict);
        result.Error.Code.Should().Be("onboarding.admin_email_taken");
        script.Requests.Where(item => item.Method != HttpMethod.Get).Should().ContainSingle("only the failed create was sent");
    }

    [Fact]
    public async Task Create_on_409_finds_a_user_that_holds_the_email_under_another_username()
    {
        var script = new Script
        {
            Override = (request, target) =>
                request.Method == HttpMethod.Post ? new HttpResponseMessage(HttpStatusCode.Conflict)
                : target.Contains("username=", StringComparison.Ordinal) ? Json(HttpStatusCode.OK, "[]")
                : target.Contains("email=", StringComparison.Ordinal) ? Json(HttpStatusCode.OK, $"[{UserJson(OtherOnboardingId)}]")
                : null,
        };
        using var harness = new IdentityHarness(script.Handle);

        var result = await Provisioner(harness).CreateOrAdoptAsync(Request, CancellationToken.None);

        result.Error.Code.Should().Be("onboarding.admin_email_taken");
    }

    [Fact]
    public async Task Create_with_an_unknown_outcome_is_not_retried_and_adopts_the_user_it_finds()
    {
        var script = new Script
        {
            Override = (request, target) =>
                request.Method == HttpMethod.Post ? new HttpResponseMessage(HttpStatusCode.ServiceUnavailable)
                : target.Contains("username=", StringComparison.Ordinal) ? Json(HttpStatusCode.OK, $"[{UserJson(OnboardingId)}]")
                : null,
        };
        using var harness = new IdentityHarness(script.Handle);

        var result = await Provisioner(harness).CreateOrAdoptAsync(Request, CancellationToken.None);

        result.IsSuccess.Should().BeTrue();
        script.Count(HttpMethod.Post, "/users").Should().Be(1, "an unsafe call is never retried");
    }

    [Fact]
    public async Task Create_with_an_unknown_outcome_and_no_user_found_is_unavailable()
    {
        var script = new Script
        {
            Override = (request, _) => request.Method == HttpMethod.Post
                ? new HttpResponseMessage(HttpStatusCode.InternalServerError)
                : Json(HttpStatusCode.OK, "[]"),
        };
        using var harness = new IdentityHarness(script.Handle);

        var result = await Provisioner(harness).CreateOrAdoptAsync(Request, CancellationToken.None);

        result.Error.Kind.Should().Be(ErrorKind.Unavailable);
        script.Count(HttpMethod.Post, "/users").Should().Be(1);
    }

    [Theory]
    [InlineData("", "a", "b")]
    [InlineData("not-an-email", "a", "b")]
    [InlineData("a@b.test", " ", "b")]
    [InlineData("a@b.test", "a", "")]
    public async Task Create_rejects_an_invalid_request_without_calling_the_identity_provider(string email, string first, string last)
    {
        using var harness = new IdentityHarness();

        var result = await Provisioner(harness).CreateOrAdoptAsync(
            new TenantAdminRequest(TenantId, OnboardingId, email, first, last), CancellationToken.None);

        result.Error.Kind.Should().Be(ErrorKind.Validation);
        harness.Handler.Calls.Should().BeEmpty();
    }

    [Fact]
    public async Task A_missing_onboarding_secret_is_an_unexpected_error_not_an_exception()
    {
        using var harness = new IdentityHarness(extra: services =>
            services.PostConfigure<IdentityOptions>(options => options.OnboardingClientSecret = null));

        var result = await Provisioner(harness).CreateOrAdoptAsync(Request, CancellationToken.None);

        result.Error.Kind.Should().Be(ErrorKind.Unexpected);
        harness.Handler.Calls.Should().BeEmpty();
    }

    [Fact]
    public async Task Invite_lifetime_72_00_00_is_72_days_in_dotnet_and_fails_validation()
    {
        var script = new Script { Override = (request, target) => InviteRoutes(request, target, HttpStatusCode.NoContent) };
        using var harness = new IdentityHarness(script.Handle, inviteLifetime: "72:00:00");

        var act = async () => await Provisioner(harness).SendInviteAsync(UserId, OnboardingId, CancellationToken.None);

        await act.Should().ThrowAsync<Microsoft.Extensions.Options.OptionsValidationException>()
            .WithMessage("*InviteLinkLifetime*");
    }

    [Fact]
    public async Task Invite_lifetime_3_00_00_00_gives_a_lifespan_of_259200_seconds()
    {
        var script = new Script { Override = (request, target) => InviteRoutes(request, target, HttpStatusCode.NoContent) };
        using var harness = new IdentityHarness(script.Handle, inviteLifetime: "3.00:00:00");

        await Provisioner(harness).SendInviteAsync(UserId, OnboardingId, CancellationToken.None);

        script.Requests.Single(item => item.Method == HttpMethod.Put).Target.Should().EndWith("lifespan=259200");
    }

    [Fact]
    public async Task Token_logs_name_the_admin_client_kind_and_say_nothing_about_a_provisioner()
    {
        using var harness = new IdentityHarness(_ => new HttpResponseMessage(HttpStatusCode.NoContent));
        harness.Handler.TokenStatus = 401;

        await Provisioner(harness).GetAsync(UserId, CancellationToken.None);

        var token = harness.Logs.GetSnapshot().Where(record => record.Category.EndsWith("AdminTokenProvider", StringComparison.Ordinal)).ToList();
        token.Should().NotBeEmpty();
        token.Should().OnlyContain(record => record.Message.Contains("Onboarding", StringComparison.Ordinal)
            && !record.Message.Contains("Provisioner", StringComparison.Ordinal));
    }

    // Role ---------------------------------------------------------------------------------------------------

    private static string AvailableRole(string role = "tenant-admin", string client = "cotejo-api") =>
        $$"""[{"id":"11111111-0000-4000-8000-000000000001","role":"{{role}}","client":"{{client}}","clientId":"22222222-0000-4000-8000-000000000002"}]""";

    private static HttpResponseMessage? RoleRoutes(
        HttpRequestMessage request, string target, string mappings, HttpStatusCode assignStatus = HttpStatusCode.NoContent, Guid? owner = null)
    {
        if (request.Method == HttpMethod.Get && target == $"/admin/realms/cotejo/users/{UserId}")
        {
            return Json(HttpStatusCode.OK, UserJson(owner ?? OnboardingId));
        }

        if (request.Method == HttpMethod.Get && target.EndsWith("/role-mappings", StringComparison.Ordinal))
        {
            return Json(HttpStatusCode.OK, mappings);
        }

        if (request.Method == HttpMethod.Get && target.Contains("/ui-ext/available-roles/users/", StringComparison.Ordinal))
        {
            return Json(HttpStatusCode.OK, AvailableRole());
        }

        return request.Method == HttpMethod.Post && target.Contains("/role-mappings/clients/", StringComparison.Ordinal)
            ? new HttpResponseMessage(assignStatus)
            : null;
    }

    [Fact]
    public async Task Assign_posts_only_the_tenant_admin_client_role()
    {
        var script = new Script { Override = (request, target) => RoleRoutes(request, target, "{}") };
        using var harness = new IdentityHarness(script.Handle);

        var result = await Provisioner(harness).AssignTenantAdminRoleAsync(UserId, OnboardingId, CancellationToken.None);

        result.IsSuccess.Should().BeTrue();
        var (_, target, body) = script.Requests.Single(item => item.Method == HttpMethod.Post);
        target.Should().Be($"/admin/realms/cotejo/users/{UserId}/role-mappings/clients/22222222-0000-4000-8000-000000000002");
        var roles = JsonNode.Parse(body)!.AsArray();
        roles.Should().ContainSingle();
        roles[0]!["name"]!.GetValue<string>().Should().Be("tenant-admin");
        roles[0]!["id"]!.GetValue<string>().Should().Be("11111111-0000-4000-8000-000000000001");
    }

    [Fact]
    public async Task Assign_is_safe_to_repeat_when_the_role_is_already_mapped()
    {
        const string mapped = """{"clientMappings":{"cotejo-api":{"id":"x","client":"cotejo-api","mappings":[{"id":"1","name":"tenant-admin"}]}}}""";
        var script = new Script { Override = (request, target) => RoleRoutes(request, target, mapped) };
        using var harness = new IdentityHarness(script.Handle);

        var first = await Provisioner(harness).AssignTenantAdminRoleAsync(UserId, OnboardingId, CancellationToken.None);
        var second = await Provisioner(harness).AssignTenantAdminRoleAsync(UserId, OnboardingId, CancellationToken.None);

        first.IsSuccess.Should().BeTrue();
        second.IsSuccess.Should().BeTrue();
        script.Requests.Should().NotContain(item => item.Method != HttpMethod.Get, "nothing is written when the role is mapped");
    }

    [Fact]
    public async Task Assign_failure_is_unavailable_and_the_unsafe_call_is_not_retried_and_a_new_call_succeeds()
    {
        var status = HttpStatusCode.ServiceUnavailable;
        var script = new Script { Override = (request, target) => RoleRoutes(request, target, "{}", status) };
        using var harness = new IdentityHarness(script.Handle);

        var failed = await Provisioner(harness).AssignTenantAdminRoleAsync(UserId, OnboardingId, CancellationToken.None);
        status = HttpStatusCode.NoContent;
        var repeated = await Provisioner(harness).AssignTenantAdminRoleAsync(UserId, OnboardingId, CancellationToken.None);

        failed.Error.Kind.Should().Be(ErrorKind.Unavailable);
        script.Count(HttpMethod.Post, "/role-mappings/clients/").Should().Be(2, "one per call, none retried");
        repeated.IsSuccess.Should().BeTrue();
    }

    [Fact]
    public async Task Assign_does_nothing_for_a_user_another_onboarding_created()
    {
        var script = new Script { Override = (request, target) => RoleRoutes(request, target, "{}", owner: OtherOnboardingId) };
        using var harness = new IdentityHarness(script.Handle);

        var result = await Provisioner(harness).AssignTenantAdminRoleAsync(UserId, OnboardingId, CancellationToken.None);

        result.Error.Kind.Should().Be(ErrorKind.NotFound);
        script.Requests.Should().NotContain(item => item.Method != HttpMethod.Get);
    }

    [Fact]
    public async Task Assign_reports_unexpected_when_the_tenant_admin_role_is_not_available()
    {
        var script = new Script
        {
            Override = (request, target) => target.Contains("/ui-ext/", StringComparison.Ordinal)
                ? Json(HttpStatusCode.OK, AvailableRole(role: "analyst"))
                : RoleRoutes(request, target, "{}"),
        };
        using var harness = new IdentityHarness(script.Handle);

        var result = await Provisioner(harness).AssignTenantAdminRoleAsync(UserId, OnboardingId, CancellationToken.None);

        result.Error.Kind.Should().Be(ErrorKind.Unexpected);
        script.Requests.Should().NotContain(item => item.Method == HttpMethod.Post);
    }

    // Invite -------------------------------------------------------------------------------------------------

    private static HttpResponseMessage? InviteRoutes(HttpRequestMessage request, string target, HttpStatusCode inviteStatus, Guid? owner = null) =>
        request.Method == HttpMethod.Get && target == $"/admin/realms/cotejo/users/{UserId}"
            ? Json(HttpStatusCode.OK, UserJson(owner ?? OnboardingId))
            : request.Method == HttpMethod.Put && target.Contains("/execute-actions-email", StringComparison.Ordinal)
                ? new HttpResponseMessage(inviteStatus)
                : null;

    [Fact]
    public async Task Invite_uses_the_keycloak_execute_actions_email_with_a_72_hour_lifespan_by_default()
    {
        var script = new Script { Override = (request, target) => InviteRoutes(request, target, HttpStatusCode.NoContent) };
        using var harness = new IdentityHarness(script.Handle);

        var result = await Provisioner(harness).SendInviteAsync(UserId, OnboardingId, CancellationToken.None);

        result.IsSuccess.Should().BeTrue();
        var (_, target, body) = script.Requests.Single(item => item.Method == HttpMethod.Put);
        target.Should().Be($"/admin/realms/cotejo/users/{UserId}/execute-actions-email?lifespan=259200");
        JsonNode.Parse(body)!.AsArray().Select(node => node!.GetValue<string>())
            .Should().BeEquivalentTo("UPDATE_PASSWORD", "VERIFY_EMAIL");
    }

    [Fact]
    public async Task Invite_lifespan_follows_Onboarding_InviteLinkLifetime()
    {
        var script = new Script { Override = (request, target) => InviteRoutes(request, target, HttpStatusCode.NoContent) };
        using var harness = new IdentityHarness(script.Handle, inviteLifetime: "1.00:00:00");

        await Provisioner(harness).SendInviteAsync(UserId, OnboardingId, CancellationToken.None);

        script.Requests.Single(item => item.Method == HttpMethod.Put).Target.Should().EndWith("lifespan=86400");
    }

    [Fact]
    public async Task Invite_is_not_retried_on_failure()
    {
        var script = new Script { Override = (request, target) => InviteRoutes(request, target, HttpStatusCode.InternalServerError) };
        using var harness = new IdentityHarness(script.Handle);

        var result = await Provisioner(harness).SendInviteAsync(UserId, OnboardingId, CancellationToken.None);

        result.Error.Kind.Should().Be(ErrorKind.Unavailable);
        script.Count(HttpMethod.Put, "/execute-actions-email").Should().Be(1, "an unsafe call is never retried");
    }

    [Fact]
    public async Task Invite_is_not_sent_to_a_user_another_onboarding_created()
    {
        var script = new Script { Override = (request, target) => InviteRoutes(request, target, HttpStatusCode.NoContent, OtherOnboardingId) };
        using var harness = new IdentityHarness(script.Handle);

        var result = await Provisioner(harness).SendInviteAsync(UserId, OnboardingId, CancellationToken.None);

        result.Error.Kind.Should().Be(ErrorKind.NotFound);
        script.Requests.Should().NotContain(item => item.Method == HttpMethod.Put);
    }

    [Theory]
    [InlineData("not-a-guid")]
    [InlineData("../../clients")]
    public async Task A_user_id_that_is_not_a_guid_is_not_found_without_calling_the_identity_provider(string userId)
    {
        using var harness = new IdentityHarness();

        var result = await Provisioner(harness).SendInviteAsync(userId, OnboardingId, CancellationToken.None);

        result.Error.Kind.Should().Be(ErrorKind.NotFound);
        harness.Handler.Calls.Should().BeEmpty();
    }

    // Get and delete (used by abandon onboarding and resend invite) -----------------------------------------------------

    [Fact]
    public async Task Get_reads_the_ids_and_delete_removes_only_a_user_this_onboarding_created()
    {
        var script = new Script
        {
            Override = (request, target) => request.Method == HttpMethod.Delete
                ? new HttpResponseMessage(HttpStatusCode.NoContent)
                : Json(HttpStatusCode.OK, UserJson(OnboardingId)),
        };
        using var harness = new IdentityHarness(script.Handle);

        var user = await Provisioner(harness).GetAsync(UserId, CancellationToken.None);
        var foreign = await Provisioner(harness).DeleteAsync(UserId, OtherOnboardingId, CancellationToken.None);
        var own = await Provisioner(harness).DeleteAsync(UserId, OnboardingId, CancellationToken.None);

        user.Value.OnboardingId.Should().Be(OnboardingId);
        user.Value.TenantId.Should().Be(TenantId);
        foreign.Error.Kind.Should().Be(ErrorKind.NotFound);
        own.IsSuccess.Should().BeTrue();
        script.Count(HttpMethod.Delete, UserId).Should().Be(1);
    }

    [Theory]
    [InlineData("true", true)]
    [InlineData("false", false)]
    [InlineData("null", false)]
    public async Task Get_reports_whether_the_admin_verified_the_email(string emailVerified, bool expected)
    {
        var script = new Script
        {
            Override = (_, _) => Json(HttpStatusCode.OK, UserJson(OnboardingId).Replace("\"email\"", $"\"emailVerified\":{emailVerified},\"email\"", StringComparison.Ordinal)),
        };
        using var harness = new IdentityHarness(script.Handle);

        var user = await Provisioner(harness).GetAsync(UserId, CancellationToken.None);

        user.Value.EmailVerified.Should().Be(expected);
    }

    // Logging --------------------------------------------------------------------------------------------------

    [Fact]
    public async Task No_captured_log_or_error_contains_the_planted_email_names_password_token_secret_or_response_body()
    {
        var echo = $"echo {Email} {FirstName} {LastName} {Password} {IdentityHarness.Token} {IdentityHarness.OnboardingSecret}";
        var script = new Script { Override = (_, _) => Json(HttpStatusCode.InternalServerError, $$"""{"error":"{{echo}}"}""") };
        using var harness = new IdentityHarness(script.Handle);
        var provisioner = Provisioner(harness);

        var results = new List<Result>
        {
            await provisioner.CreateOrAdoptAsync(Request, CancellationToken.None),
            await provisioner.AssignTenantAdminRoleAsync(UserId, OnboardingId, CancellationToken.None),
            await provisioner.SendInviteAsync(UserId, OnboardingId, CancellationToken.None),
            await provisioner.GetAsync(UserId, CancellationToken.None),
            await provisioner.DeleteAsync(UserId, OnboardingId, CancellationToken.None),
        };

        // A refused token request whose body echoes the secret, and a lookup that finds a user (adoption log path).
        harness.Handler.TokenStatus = 401;
        harness.Handler.TokenBody = $"{{\"error\":\"{IdentityHarness.OnboardingSecret} {Email}\"}}";
        harness.Time.Advance(TimeSpan.FromHours(1));
        results.Add(await provisioner.CreateOrAdoptAsync(Request, CancellationToken.None));

        var adopting = new Script
        {
            Override = (request, target) =>
                request.Method == HttpMethod.Post ? new HttpResponseMessage(HttpStatusCode.Conflict)
                : Json(HttpStatusCode.OK, $"[{UserJson(OnboardingId)}]"),
        };
        using var adoptingHarness = new IdentityHarness(adopting.Handle);
        results.Add(await Provisioner(adoptingHarness).CreateOrAdoptAsync(Request, CancellationToken.None));

        results.Should().NotBeEmpty();
        var planted = new[] { Email, Email.ToLowerInvariant(), FirstName, LastName, Password, IdentityHarness.Token, IdentityHarness.OnboardingSecret, "PLANTED" };
        foreach (var result in results.Where(item => item.IsFailure))
        {
            planted.Should().NotContain(value => result.Error.Message.Contains(value, StringComparison.OrdinalIgnoreCase));
        }

        foreach (var logs in new[] { harness.Logs, adoptingHarness.Logs })
        {
            var records = logs.GetSnapshot();
            records.Should().NotBeEmpty();
            records.Select(Everything).Should().NotContain(
                text => planted.Any(value => text.Contains(value, StringComparison.OrdinalIgnoreCase)));
        }
    }

    [Fact]
    public void The_request_and_user_records_print_no_personal_data()
    {
        Request.ToString().Should().NotContainAny(Email, FirstName, LastName);
        new TenantAdminUser(UserId, TenantId, OnboardingId).ToString().Should().NotContain(UserId);
    }

    private static string Everything(FakeLogRecord record) =>
        string.Join(
            '\n',
            record.Category,
            record.Message,
            record.Exception?.ToString(),
            string.Join(';', record.StructuredState?.Select(pair => $"{pair.Key}={pair.Value}") ?? []),
            string.Join(';', record.Scopes.Select(scope => scope?.ToString())));
}
