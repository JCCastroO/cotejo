using System.Net;
using System.Net.Http.Json;
using System.Text.Json.Nodes;
using Cotejo.Application.Tenancy.Onboarding;
using Cotejo.Domain.Results;
using Cotejo.Identity.IntegrationTests.Infrastructure;

namespace Cotejo.Identity.IntegrationTests;

/// <summary>
/// ADR-0014 sections 5 to 7 against a real Keycloak 26.8 (Development realm file) and Mailpit: the first tenant
/// admin is created or adopted, gets the <c>tenant-admin</c> role once, and receives exactly one invite e-mail.
/// </summary>
[Collection(KeycloakCollection.Name)]
public sealed class TenantAdminProvisionerKeycloakTests(KeycloakFixture keycloak) : IDisposable
{
    private const string Realm = "admin/realms/cotejo";

    private readonly KeycloakTestClient _keycloak = new(keycloak);

    public void Dispose() => _keycloak.Dispose();

    private static TenantAdminRequest NewRequest(Guid? onboardingId = null, string? email = null) => new(
        Guid.CreateVersion7(),
        onboardingId ?? Guid.CreateVersion7(),
        email ?? $"admin-{Guid.NewGuid():N}@invite.cotejo.test",
        "Ada",
        "Admin");

    [Fact]
    public async Task Create_sets_the_attributes_the_e_mail_and_the_required_actions_and_a_repeat_adopts_the_same_user()
    {
        var request = NewRequest();

        var created = await _keycloak.Provisioner.CreateOrAdoptAsync(request, CancellationToken.None);
        var adopted = await _keycloak.Provisioner.CreateOrAdoptAsync(request, CancellationToken.None);

        created.IsSuccess.Should().BeTrue(created.IsFailure ? created.Error.Message : string.Empty);
        adopted.IsSuccess.Should().BeTrue(adopted.IsFailure ? adopted.Error.Message : string.Empty);
        adopted.Value.UserId.Should().Be(created.Value.UserId);

        var user = await ReadUserAsync(created.Value.UserId);
        user["email"]!.GetValue<string>().Should().Be(request.Email);
        user["username"]!.GetValue<string>().Should().Be(request.Email);
        user["enabled"]!.GetValue<bool>().Should().BeTrue();
        user["emailVerified"]!.GetValue<bool>().Should().BeFalse();
        user["requiredActions"]!.AsArray().Select(node => node!.GetValue<string>())
            .Should().BeEquivalentTo("UPDATE_PASSWORD", "VERIFY_EMAIL");
        user["attributes"]!["tenant_id"]![0]!.GetValue<string>().Should().Be(request.TenantId.ToString());
        user["attributes"]!["cotejo.onboarding_id"]![0]!.GetValue<string>().Should().Be(request.OnboardingId.ToString());
    }

    [Fact]
    public async Task Create_for_an_e_mail_held_by_another_onboarding_or_a_seeded_user_is_email_taken_and_changes_nothing()
    {
        var first = NewRequest();
        (await _keycloak.Provisioner.CreateOrAdoptAsync(first, CancellationToken.None)).IsSuccess.Should().BeTrue();

        var competing = await _keycloak.Provisioner.CreateOrAdoptAsync(
            NewRequest(email: first.Email.ToUpperInvariant()), CancellationToken.None);
        var seeded = await _keycloak.Provisioner.CreateOrAdoptAsync(
            NewRequest(email: "viewer-a@tenant-a.cotejo.test"), CancellationToken.None);

        competing.Error.Kind.Should().Be(ErrorKind.Conflict);
        competing.Error.Code.Should().Be("onboarding.admin_email_taken");
        seeded.Error.Code.Should().Be("onboarding.admin_email_taken");

        var user = await FindByUsernameAsync(first.Email);
        user["attributes"]!["tenant_id"]![0]!.GetValue<string>().Should().Be(first.TenantId.ToString());
        user["attributes"]!["cotejo.onboarding_id"]![0]!.GetValue<string>().Should().Be(first.OnboardingId.ToString());
    }

    [Fact]
    public async Task Assign_gives_the_tenant_admin_client_role_once_and_repeating_has_no_further_effect()
    {
        var request = NewRequest();
        var user = (await _keycloak.Provisioner.CreateOrAdoptAsync(request, CancellationToken.None)).Value;

        var first = await _keycloak.Provisioner.AssignTenantAdminRoleAsync(user.UserId, request.OnboardingId, CancellationToken.None);
        var second = await _keycloak.Provisioner.AssignTenantAdminRoleAsync(user.UserId, request.OnboardingId, CancellationToken.None);

        first.IsSuccess.Should().BeTrue(first.IsFailure ? first.Error.Message : string.Empty);
        second.IsSuccess.Should().BeTrue(second.IsFailure ? second.Error.Message : string.Empty);

        var token = await _keycloak.TokenAsync("cotejo-onboarding", KeycloakFixture.OnboardingSecret);
        using var mappings = await _keycloak.AdminAsync(HttpMethod.Get, $"{Realm}/users/{user.UserId}/role-mappings", token);
        var all = (await mappings.Content.ReadFromJsonAsync<JsonObject>())!;
        all["realmMappings"]?.AsArray().Select(node => node!["name"]!.GetValue<string>()).Should().NotContain("tenant-admin");
        all["clientMappings"]!.AsObject().Should().ContainSingle().Which.Key.Should().Be("cotejo-api");
        all["clientMappings"]!["cotejo-api"]!["mappings"]!.AsArray().Select(node => node!["name"]!.GetValue<string>())
            .Should().Equal("tenant-admin");
    }

    [Fact]
    public async Task Assign_and_invite_refuse_a_user_this_onboarding_did_not_create()
    {
        var seeded = await FindByUsernameAsync("viewer-a");
        var userId = seeded["id"]!.GetValue<string>();

        var assign = await _keycloak.Provisioner.AssignTenantAdminRoleAsync(userId, Guid.NewGuid(), CancellationToken.None);
        var invite = await _keycloak.Provisioner.SendInviteAsync(userId, Guid.NewGuid(), CancellationToken.None);
        var delete = await _keycloak.Provisioner.DeleteAsync(userId, Guid.NewGuid(), CancellationToken.None);

        assign.Error.Kind.Should().Be(ErrorKind.NotFound);
        invite.Error.Kind.Should().Be(ErrorKind.NotFound);
        delete.Error.Kind.Should().Be(ErrorKind.NotFound);
        (await FindByUsernameAsync("viewer-a"))["id"]!.GetValue<string>().Should().Be(userId);
    }

    [Fact]
    public async Task Invite_delivers_exactly_one_e_mail_to_mailpit_with_the_realm_sender()
    {
        var request = NewRequest();
        var user = (await _keycloak.Provisioner.CreateOrAdoptAsync(request, CancellationToken.None)).Value;

        var sent = await _keycloak.Provisioner.SendInviteAsync(user.UserId, request.OnboardingId, CancellationToken.None);

        sent.IsSuccess.Should().BeTrue(sent.IsFailure ? sent.Error.Message : string.Empty);
        using var mailpit = new HttpClient { BaseAddress = keycloak.MailpitAddress };
        var messages = new List<JsonObject>();
        for (var attempt = 0; attempt < 20 && messages.Count == 0; attempt++)
        {
            messages = await MessagesToAsync(mailpit, request.Email);
            if (messages.Count == 0)
            {
                await Task.Delay(500);
            }
        }

        // Keycloak sends synchronously; a second look after a pause proves nothing more arrives.
        await Task.Delay(1500);
        messages = await MessagesToAsync(mailpit, request.Email);

        messages.Should().ContainSingle("exactly one invite is sent");
        messages[0]["From"]!["Address"]!.GetValue<string>().Should().Be("no-reply@cotejo.test");
    }

    [Fact]
    public async Task Get_and_delete_work_for_a_user_this_onboarding_created()
    {
        var request = NewRequest();
        var user = (await _keycloak.Provisioner.CreateOrAdoptAsync(request, CancellationToken.None)).Value;

        var read = await _keycloak.Provisioner.GetAsync(user.UserId, CancellationToken.None);
        var deleted = await _keycloak.Provisioner.DeleteAsync(user.UserId, request.OnboardingId, CancellationToken.None);
        var again = await _keycloak.Provisioner.GetAsync(user.UserId, CancellationToken.None);

        read.Value.TenantId.Should().Be(request.TenantId);
        read.Value.OnboardingId.Should().Be(request.OnboardingId);
        deleted.IsSuccess.Should().BeTrue();
        again.Error.Kind.Should().Be(ErrorKind.NotFound);
    }

    private static async Task<List<JsonObject>> MessagesToAsync(HttpClient mailpit, string address)
    {
        var all = (await mailpit.GetFromJsonAsync<JsonObject>("api/v1/messages?limit=500"))!["messages"]!.AsArray();
        return [.. all.Select(item => item!.AsObject()).Where(item =>
            item["To"]!.AsArray().Any(to => string.Equals(to!["Address"]!.GetValue<string>(), address, StringComparison.OrdinalIgnoreCase)))];
    }

    private async Task<JsonObject> ReadUserAsync(string userId)
    {
        using var response = await _keycloak.AdminAsync(HttpMethod.Get, $"{Realm}/users/{userId}", await _keycloak.TokenAsync("cotejo-onboarding", KeycloakFixture.OnboardingSecret));
        response.StatusCode.Should().NotBe(HttpStatusCode.Forbidden);
        return (await response.Content.ReadFromJsonAsync<JsonObject>())!;
    }

    private async Task<JsonObject> FindByUsernameAsync(string username)
    {
        var token = await _keycloak.TokenAsync("cotejo-onboarding", KeycloakFixture.OnboardingSecret);
        using var response = await _keycloak.AdminAsync(
            HttpMethod.Get, $"{Realm}/users?username={Uri.EscapeDataString(username)}&exact=true&briefRepresentation=false", token);
        response.EnsureSuccessStatusCode();
        return (await response.Content.ReadFromJsonAsync<JsonArray>())!.Single()!.AsObject();
    }
}
