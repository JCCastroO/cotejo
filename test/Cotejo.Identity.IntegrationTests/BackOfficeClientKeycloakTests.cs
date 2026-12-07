using System.Net;
using System.Text.Json.Nodes;
using Cotejo.Application.Tenancy;
using Cotejo.Domain.Results;
using Cotejo.Identity.IntegrationTests.Infrastructure;

namespace Cotejo.Identity.IntegrationTests;

/// <summary>
/// ADR-0014 section 1 against a real Keycloak 26.8 with the Development realm file: the token contract of the
/// back-office token (issue #140) and the rule that the provisioner's adapter never sees or changes the
/// <c>cotejo-backoffice-*</c> clients.
/// </summary>
[Collection(KeycloakCollection.Name)]
public sealed class BackOfficeClientKeycloakTests(KeycloakFixture keycloak) : IDisposable
{
    private const string BackOfficeClientId = "cotejo-backoffice-dev";
    private const string BackOfficeSecret = "DEV-ONLY-backoffice-dev-secret";

    private readonly KeycloakTestClient _keycloak = new(keycloak);

    public void Dispose() => _keycloak.Dispose();

    [Fact]
    public async Task Token_contract_the_back_office_token_has_no_tenant_id_principal_type_platform_and_roles_platform_admin()
    {
        var claims = KeycloakTestClient.ClaimsOf(await _keycloak.TokenAsync(BackOfficeClientId, BackOfficeSecret));

        claims.ContainsKey("tenant_id").Should().BeFalse("a platform token carries no tenant (ADR-0014 section 1)");
        claims["principal_type"]!.GetValue<string>().Should().Be("platform");
        claims["roles"]!.AsArray().Select(role => role!.GetValue<string>()).Should().Equal("platform-admin");
        claims["azp"]!.GetValue<string>().Should().Be(BackOfficeClientId);
        claims["sub"]!.GetValue<string>().Should().NotBeNullOrWhiteSpace();
        Audiences(claims).Should().Contain("cotejo-api");
        (claims["exp"]!.GetValue<long>() - claims["iat"]!.GetValue<long>()).Should().Be(300);
    }

    [Fact]
    public async Task The_back_office_client_cannot_get_a_user_style_token_with_the_password_grant()
    {
        using var http = new HttpClient { BaseAddress = keycloak.BaseAddress };

        using var response = await http.PostAsync(
            "realms/cotejo/protocol/openid-connect/token",
            new FormUrlEncodedContent(new Dictionary<string, string>
            {
                ["grant_type"] = "password",
                ["client_id"] = BackOfficeClientId,
                ["client_secret"] = BackOfficeSecret,
                ["username"] = "tenant-admin-a",
                ["password"] = "DEV-ONLY-not-a-secret",
            }));

        response.StatusCode.Should().NotBe(HttpStatusCode.OK, "the client is client credentials only");
    }

    [Fact]
    public async Task The_provisioner_adapter_neither_lists_nor_overwrites_the_back_office_client()
    {
        var before = await _keycloak.FindClientAsync(BackOfficeClientId);
        before.Should().NotBeNull();

        foreach (var tenant in new[] { Guid.NewGuid(), Guid.Parse("00000000-5eed-0000-0000-000000000001") })
        {
            var listed = await _keycloak.Manager.ListAsync(tenant, CancellationToken.None);
            listed.IsSuccess.Should().BeTrue();
            listed.Value.Select(summary => summary.ClientId).Should().NotContain(BackOfficeClientId);
        }

        var recreated = await _keycloak.Manager.CreateAsync(Guid.NewGuid(), BackOfficeClientId, "taken over", CancellationToken.None);
        recreated.IsFailure.Should().BeTrue();
        recreated.Error.Kind.Should().BeOneOf(ErrorKind.Validation, ErrorKind.Conflict);

        var after = await _keycloak.FindClientAsync(BackOfficeClientId);
        after!["name"]!.GetValue<string>().Should().Be(before!["name"]!.GetValue<string>());
        MapperValue(after, "principal_type").Should().Be("platform");
        after["protocolMappers"]!.AsArray().Select(mapper => mapper!["name"]!.GetValue<string>())
            .Should().BeEquivalentTo(before["protocolMappers"]!.AsArray().Select(mapper => mapper!["name"]!.GetValue<string>()));
    }

    private static string? MapperValue(JsonObject client, string claim) =>
        client["protocolMappers"]!.AsArray()
            .Select(mapper => mapper!.AsObject())
            .FirstOrDefault(mapper => mapper["config"]?["claim.name"]?.GetValue<string>() == claim)?["config"]!["claim.value"]!.GetValue<string>();

    private static IEnumerable<string> Audiences(JsonObject claims) =>
        claims["aud"] is JsonArray array
            ? array.Select(item => item!.GetValue<string>())
            : [claims["aud"]!.GetValue<string>()];
}
