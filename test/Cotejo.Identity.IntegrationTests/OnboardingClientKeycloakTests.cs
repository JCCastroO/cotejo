using System.Net;
using System.Net.Http.Json;
using System.Text.Json.Nodes;
using Cotejo.Identity.IntegrationTests.Infrastructure;

namespace Cotejo.Identity.IntegrationTests;

/// <summary>
/// ADR-0014 sections 6 and 7 against a real Keycloak 26.8 with the Development realm file: the
/// <c>cotejo-onboarding</c> client may manage users and nothing else, and the realm SMTP delivers to Mailpit.
/// </summary>
[Collection(KeycloakCollection.Name)]
public sealed class OnboardingClientKeycloakTests(KeycloakFixture keycloak) : IDisposable
{
    private const string OnboardingClientId = "cotejo-onboarding";
    private const string Realm = "admin/realms/cotejo";

    private readonly KeycloakTestClient _keycloak = new(keycloak);

    public void Dispose() => _keycloak.Dispose();

    [Fact]
    public async Task Onboarding_token_can_view_and_manage_users()
    {
        var token = await OnboardingTokenAsync();

        using var list = await _keycloak.AdminAsync(HttpMethod.Get, $"{Realm}/users?username=tenant-admin-a&exact=true", token);
        list.StatusCode.Should().Be(HttpStatusCode.OK);
        var userId = (await list.Content.ReadFromJsonAsync<JsonArray>())!.Single()!["id"]!.GetValue<string>();

        using var update = await _keycloak.AdminAsync(
            HttpMethod.Put,
            $"{Realm}/users/{userId}",
            token,
            new JsonObject { ["firstName"] = "tenant-admin" });
        update.StatusCode.Should().Be(HttpStatusCode.NoContent);
    }

    [Fact]
    public async Task Onboarding_token_cannot_read_a_client_secret_or_manage_clients()
    {
        var token = await OnboardingTokenAsync();
        var provisioner = (await _keycloak.FindClientAsync("cotejo-provisioner"))!["id"]!.GetValue<string>();

        using var secret = await _keycloak.AdminAsync(HttpMethod.Get, $"{Realm}/clients/{provisioner}/client-secret", token);
        secret.StatusCode.Should().Be(HttpStatusCode.Forbidden);

        using var list = await _keycloak.AdminAsync(HttpMethod.Get, $"{Realm}/clients", token);
        list.StatusCode.Should().Be(HttpStatusCode.Forbidden);

        using var create = await _keycloak.AdminAsync(
            HttpMethod.Post,
            $"{Realm}/clients",
            token,
            new JsonObject { ["clientId"] = "onboarding-must-not-create-this", ["serviceAccountsEnabled"] = true });
        create.StatusCode.Should().Be(HttpStatusCode.Forbidden);
    }

    [Fact]
    public async Task Onboarding_token_cannot_update_the_realm()
    {
        var token = await OnboardingTokenAsync();

        using var update = await _keycloak.AdminAsync(
            HttpMethod.Put,
            Realm,
            token,
            new JsonObject { ["smtpServer"] = new JsonObject { ["from"] = "attacker@example.test" } });

        update.StatusCode.Should().Be(HttpStatusCode.Forbidden);
    }

    [Fact]
    public async Task Onboarding_token_cannot_assign_a_realm_management_role()
    {
        var token = await OnboardingTokenAsync();
        var userId = await UserIdAsync("viewer-a", token);
        var realmManagement = (await _keycloak.FindClientAsync("realm-management"))!;
        var roleName = "realm-admin";

        // The role representation is read with the provisioner token (view-clients); the onboarding token may not.
        var provisioner = await _keycloak.ProvisionerTokenAsync();
        using var role = await _keycloak.AdminAsync(
            HttpMethod.Get, $"{Realm}/clients/{realmManagement["id"]!.GetValue<string>()}/roles/{roleName}", provisioner);
        role.StatusCode.Should().Be(HttpStatusCode.OK);
        var representation = (await role.Content.ReadFromJsonAsync<JsonObject>())!;

        using var assign = await _keycloak.AdminAsync(
            HttpMethod.Post,
            $"{Realm}/users/{userId}/role-mappings/clients/{realmManagement["id"]!.GetValue<string>()}",
            token,
            new JsonArray(representation));

        assign.StatusCode.Should().Be(HttpStatusCode.Forbidden);

        using var mapped = await _keycloak.AdminAsync(
            HttpMethod.Get,
            $"{Realm}/users/{userId}/role-mappings/clients/{realmManagement["id"]!.GetValue<string>()}",
            await OnboardingTokenAsync());
        (await mapped.Content.ReadFromJsonAsync<JsonArray>())!.Should().BeEmpty();
    }

    [Fact]
    public async Task Realm_smtp_delivers_the_invite_e_mail_to_mailpit_from_the_fixed_dev_sender()
    {
        var token = await OnboardingTokenAsync();
        var userId = await UserIdAsync("viewer-b", token);

        using var send = await _keycloak.AdminAsync(
            HttpMethod.Put,
            $"{Realm}/users/{userId}/execute-actions-email?lifespan=259200",
            token,
            new JsonArray("UPDATE_PASSWORD", "VERIFY_EMAIL"));
        send.StatusCode.Should().Be(HttpStatusCode.NoContent);

        using var mailpit = new HttpClient { BaseAddress = keycloak.MailpitAddress };
        JsonObject? message = null;
        for (var attempt = 0; attempt < 20 && message is null; attempt++)
        {
            var messages = (await mailpit.GetFromJsonAsync<JsonObject>("api/v1/messages"))!["messages"]!.AsArray();
            message = messages.Select(item => item!.AsObject()).FirstOrDefault(item =>
                item["To"]!.AsArray().Any(to => to!["Address"]!.GetValue<string>() == "viewer-b@tenant-b.cotejo.test"));
            if (message is null)
            {
                await Task.Delay(500);
            }
        }

        message.Should().NotBeNull("Keycloak must send the invite through the Mailpit SMTP configured in the realm");
        message!["From"]!["Address"]!.GetValue<string>().Should().Be("no-reply@cotejo.test");
    }

    [Fact]
    public async Task Duplicate_emails_are_rejected_by_the_realm()
    {
        var token = await OnboardingTokenAsync();

        using var response = await _keycloak.AdminAsync(
            HttpMethod.Post,
            $"{Realm}/users",
            token,
            new JsonObject
            {
                ["username"] = "someone-else",
                ["email"] = "viewer-a@tenant-a.cotejo.test",
                ["enabled"] = true,
            });

        response.StatusCode.Should().Be(HttpStatusCode.Conflict);
    }

    private async Task<string> OnboardingTokenAsync() =>
        await _keycloak.TokenAsync(OnboardingClientId, KeycloakFixture.OnboardingSecret);

    private async Task<string> UserIdAsync(string username, string token)
    {
        using var list = await _keycloak.AdminAsync(HttpMethod.Get, $"{Realm}/users?username={username}&exact=true", token);
        list.EnsureSuccessStatusCode();
        return (await list.Content.ReadFromJsonAsync<JsonArray>())!.Single()!["id"]!.GetValue<string>();
    }
}
