using System.Net;
using System.Net.Http.Json;
using System.Text.Json.Nodes;
using Cotejo.Application.Tenancy;
using Cotejo.Domain.Results;
using Cotejo.Identity.IntegrationTests.Infrastructure;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;

namespace Cotejo.Identity.IntegrationTests;

/// <summary>
/// ADR-0013 section 4 against a real Keycloak 26.8 with the Development realm file: create, list, ownership and
/// the provisioner's least privilege (ADR-0011 section 5).
/// </summary>
[Collection(KeycloakCollection.Name)]
public sealed class TenantClientManagerKeycloakTests(KeycloakFixture keycloak) : IDisposable
{
    private readonly KeycloakTestClient _keycloak = new(keycloak);

    public void Dispose() => _keycloak.Dispose();

    [Fact]
    public async Task A_created_client_has_the_representation_ADR_0011_and_ADR_0013_prescribe()
    {
        var tenant = Guid.NewGuid();
        var clientId = CredentialClientId.Generate();

        var created = await _keycloak.Manager.CreateAsync(tenant, clientId, "ERP integration", CancellationToken.None);

        created.IsSuccess.Should().BeTrue(created.IsFailure ? created.Error.Message : string.Empty);
        created.Value.ClientId.Should().Be(clientId);
        created.Value.Secret.Reveal().Should().NotBeNullOrWhiteSpace();
        created.Value.ToString().Should().NotContain(created.Value.Secret.Reveal());

        var client = await _keycloak.FindClientAsync(clientId);
        client.Should().NotBeNull();
        client!["name"]!.GetValue<string>().Should().Be("ERP integration");
        client["enabled"]!.GetValue<bool>().Should().BeTrue();
        client["publicClient"]!.GetValue<bool>().Should().BeFalse();
        client["serviceAccountsEnabled"]!.GetValue<bool>().Should().BeTrue();
        client["standardFlowEnabled"]!.GetValue<bool>().Should().BeFalse();
        client["implicitFlowEnabled"]!.GetValue<bool>().Should().BeFalse();
        client["directAccessGrantsEnabled"]!.GetValue<bool>().Should().BeFalse();
        client["attributes"]!["cotejo.managed"]!.GetValue<string>().Should().Be("true");
        client["attributes"]!["access.token.lifespan"]!.GetValue<string>().Should().Be("300");

        var mappers = client["protocolMappers"]!.AsArray().Select(node => node!.AsObject()).ToList();
        MapperClaim(mappers, "tenant_id").Should().Be(tenant.ToString());
        MapperClaim(mappers, "principal_type").Should().Be("service");
        mappers.Should().Contain(mapper => mapper["protocolMapper"]!.GetValue<string>() == "oidc-audience-mapper"
            && mapper["config"]!["included.client.audience"]!.GetValue<string>() == "cotejo-api");
        mappers.Should().Contain(mapper => mapper["protocolMapper"]!.GetValue<string>() == "oidc-hardcoded-role-mapper"
            && mapper["config"]!["role"]!.GetValue<string>() == "cotejo-api.integration");

        // The returned secret is the one Keycloak holds: the client can get a 300 s token carrying the contract claims.
        var claims = KeycloakTestClient.ClaimsOf(await _keycloak.TokenAsync(clientId, created.Value.Secret.Reveal()));
        claims["tenant_id"]!.GetValue<string>().Should().Be(tenant.ToString());
        claims["principal_type"]!.GetValue<string>().Should().Be("service");
        (claims["exp"]!.GetValue<long>() - claims["iat"]!.GetValue<long>()).Should().Be(300);
    }

    [Fact]
    public async Task Creating_the_same_client_id_twice_is_a_Conflict()
    {
        var clientId = CredentialClientId.Generate();
        (await _keycloak.Manager.CreateAsync(Guid.NewGuid(), clientId, "first", CancellationToken.None)).IsSuccess.Should().BeTrue();

        var second = await _keycloak.Manager.CreateAsync(Guid.NewGuid(), clientId, "second", CancellationToken.None);

        second.IsFailure.Should().BeTrue();
        second.Error.Kind.Should().Be(ErrorKind.Conflict);
    }

    [Fact]
    public async Task List_returns_only_the_callers_managed_clients_and_never_a_secret()
    {
        var tenant = Guid.NewGuid();
        var other = Guid.NewGuid();
        var mineOne = CredentialClientId.Generate();
        var mineTwo = CredentialClientId.Generate();
        await _keycloak.Manager.CreateAsync(tenant, mineOne, "one", CancellationToken.None);
        await _keycloak.Manager.CreateAsync(tenant, mineTwo, "two", CancellationToken.None);
        await _keycloak.Manager.CreateAsync(other, CredentialClientId.Generate(), "theirs", CancellationToken.None);

        // Prefixed and carrying the tenant mapper, but not marked managed: not owned (ADR-0011 A7).
        var unmanaged = CredentialClientId.Generate();
        var provisioner = await _keycloak.ProvisionerTokenAsync();
        using (var response = await _keycloak.AdminAsync(HttpMethod.Post, "admin/realms/cotejo/clients", provisioner, new JsonObject
        {
            ["clientId"] = unmanaged,
            ["protocolMappers"] = new JsonArray(new JsonObject
            {
                ["name"] = "tenant_id",
                ["protocol"] = "openid-connect",
                ["protocolMapper"] = "oidc-hardcoded-claim-mapper",
                ["config"] = new JsonObject { ["claim.name"] = "tenant_id", ["claim.value"] = tenant.ToString() },
            }),
        }))
        {
            response.StatusCode.Should().Be(HttpStatusCode.Created);
        }

        var listed = await _keycloak.Manager.ListAsync(tenant, CancellationToken.None);

        listed.IsSuccess.Should().BeTrue(listed.IsFailure ? listed.Error.Message : string.Empty);
        listed.Value.Select(summary => summary.ClientId).Should().BeEquivalentTo(mineOne, mineTwo);
        listed.Value.Should().OnlyContain(summary => summary.CreatedAt != null);
        listed.Value.Select(summary => summary.Label).Should().BeEquivalentTo("one", "two");
        listed.Value.Select(summary => summary.ClientId).Should().NotContain("cotejo-api").And.NotContain("cotejo-provisioner");
    }

    [Fact]
    public async Task Rotate_makes_the_old_secret_invalid_client_and_the_new_one_work()
    {
        var tenant = Guid.NewGuid();
        var clientId = CredentialClientId.Generate();
        var created = await _keycloak.Manager.CreateAsync(tenant, clientId, "ERP", CancellationToken.None);
        var oldSecret = created.Value.Secret.Reveal();
        (await _keycloak.TokenStatusAsync(clientId, oldSecret)).Should().Be((HttpStatusCode.OK, null));

        var rotated = await _keycloak.Manager.RotateAsync(tenant, clientId, CancellationToken.None);

        rotated.IsSuccess.Should().BeTrue(rotated.IsFailure ? rotated.Error.Message : string.Empty);
        var newSecret = rotated.Value.Secret.Reveal();
        newSecret.Should().NotBe(oldSecret);
        // Keycloak 26.8 answers a wrong client secret with 401 and the OAuth code unauthorized_client (RFC 6749 allows invalid_client too).
        var refused = await _keycloak.TokenStatusAsync(clientId, oldSecret);
        refused.Status.Should().Be(HttpStatusCode.Unauthorized);
        refused.Error.Should().BeOneOf("invalid_client", "unauthorized_client");
        (await _keycloak.TokenStatusAsync(clientId, newSecret)).Should().Be((HttpStatusCode.OK, null));
    }

    [Fact]
    public async Task Revoke_deletes_the_client()
    {
        var tenant = Guid.NewGuid();
        var clientId = CredentialClientId.Generate();
        var created = await _keycloak.Manager.CreateAsync(tenant, clientId, "ERP", CancellationToken.None);

        var revoked = await _keycloak.Manager.RevokeAsync(tenant, clientId, CancellationToken.None);

        revoked.IsSuccess.Should().BeTrue(revoked.IsFailure ? revoked.Error.Message : string.Empty);
        (await _keycloak.FindClientAsync(clientId)).Should().BeNull();
        (await _keycloak.TokenStatusAsync(clientId, created.Value.Secret.Reveal())).Status.Should().Be(HttpStatusCode.Unauthorized);
        (await _keycloak.Manager.ListAsync(tenant, CancellationToken.None)).Value.Should().BeEmpty();
        (await _keycloak.Manager.RevokeAsync(tenant, clientId, CancellationToken.None)).Error.Kind.Should().Be(ErrorKind.NotFound);
    }

    [Theory]
    [InlineData("cotejo-api")]
    [InlineData("cotejo-provisioner")]
    [InlineData("cotejo-web")]
    [InlineData("cotejo-dev")]
    public async Task A_tenant_gets_NotFound_for_another_tenants_client_and_for_platform_clients(string platformClient)
    {
        var owner = Guid.NewGuid();
        var intruder = Guid.NewGuid();
        var clientId = CredentialClientId.Generate();
        var created = await _keycloak.Manager.CreateAsync(owner, clientId, "ERP", CancellationToken.None);

        var rotateOther = await _keycloak.Manager.RotateAsync(intruder, clientId, CancellationToken.None);
        var revokeOther = await _keycloak.Manager.RevokeAsync(intruder, clientId, CancellationToken.None);
        var rotatePlatform = await _keycloak.Manager.RotateAsync(intruder, platformClient, CancellationToken.None);
        var revokePlatform = await _keycloak.Manager.RevokeAsync(intruder, platformClient, CancellationToken.None);

        rotateOther.Error.Kind.Should().Be(ErrorKind.NotFound);
        revokeOther.Error.Kind.Should().Be(ErrorKind.NotFound);
        rotatePlatform.Error.Kind.Should().Be(ErrorKind.NotFound);
        revokePlatform.Error.Kind.Should().Be(ErrorKind.NotFound);

        // Nothing changed: the owner's client still exists with its original secret, and the platform client survives.
        (await _keycloak.TokenStatusAsync(clientId, created.Value.Secret.Reveal())).Should().Be((HttpStatusCode.OK, null));
        (await _keycloak.FindClientAsync(platformClient)).Should().NotBeNull();
    }

    [Fact]
    public async Task The_provisioner_token_gets_403_on_users_and_on_realm_update()
    {
        var token = await _keycloak.ProvisionerTokenAsync();

        using var users = await _keycloak.AdminAsync(HttpMethod.Get, "admin/realms/cotejo/users", token);
        using var realm = await _keycloak.AdminAsync(
            HttpMethod.Put, "admin/realms/cotejo", token, new JsonObject { ["displayName"] = "tampered" });
        using var clients = await _keycloak.AdminAsync(HttpMethod.Get, "admin/realms/cotejo/clients", token);

        users.StatusCode.Should().Be(HttpStatusCode.Forbidden);
        realm.StatusCode.Should().Be(HttpStatusCode.Forbidden);
        clients.StatusCode.Should().Be(HttpStatusCode.OK, "view-clients and manage-clients are the provisioner's only rights");
    }

    [Fact]
    public async Task An_unreachable_Keycloak_is_Unavailable_and_never_an_exception()
    {
        var builder = Host.CreateApplicationBuilder();
        builder.Configuration.AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["Identity:BaseAddress"] = "http://127.0.0.1:1",
            ["Identity:ProvisionerClientSecret"] = KeycloakFixture.ProvisionerSecret,
        });
        builder.AddIdentity();
        using var host = builder.Build();
        var manager = host.Services.GetRequiredService<ITenantClientManager>();

        var created = await manager.CreateAsync(Guid.NewGuid(), CredentialClientId.Generate(), "x", CancellationToken.None);
        var listed = await manager.ListAsync(Guid.NewGuid(), CancellationToken.None);

        created.Error.Kind.Should().Be(ErrorKind.Unavailable);
        listed.Error.Kind.Should().Be(ErrorKind.Unavailable);
    }

    private static string MapperClaim(List<JsonObject> mappers, string claim) => mappers
        .Single(mapper => mapper["config"]!["claim.name"]?.GetValue<string>() == claim)["config"]!["claim.value"]!.GetValue<string>();
}
