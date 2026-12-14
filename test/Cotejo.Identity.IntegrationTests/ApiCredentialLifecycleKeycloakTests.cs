using System.Net;
using Cotejo.Application.Abstractions.MultiTenancy;
using Cotejo.Application.Tenancy;
using Cotejo.Application.Tenancy.ApiCredentials;
using Cotejo.Domain.Results;
using Cotejo.Identity.IntegrationTests.Infrastructure;

namespace Cotejo.Identity.IntegrationTests;

/// <summary>
/// Issue #132, ADR-0013: the rotate and revoke handlers (the ones behind the endpoints) against a real Keycloak 26.8.
/// </summary>
[Collection(KeycloakCollection.Name)]
public sealed class ApiCredentialLifecycleKeycloakTests(KeycloakFixture keycloak) : IDisposable
{
    private readonly KeycloakTestClient _keycloak = new(keycloak);

    public void Dispose() => _keycloak.Dispose();

    [Fact]
    public async Task Rotate_returns_a_new_secret_and_the_old_one_gets_invalid_client()
    {
        var tenant = new FixedTenant(Guid.NewGuid());
        var clientId = CredentialClientId.Generate();
        var created = await _keycloak.Manager.CreateAsync(tenant.TenantId, clientId, "ERP", CancellationToken.None);
        var oldSecret = created.Value.Secret.Reveal();

        var rotated = await new RotateApiCredentialHandler(tenant, _keycloak.Manager, NoopAudit.For(tenant))
            .Handle(new RotateApiCredentialCommand(clientId), CancellationToken.None);

        rotated.IsSuccess.Should().BeTrue(rotated.IsFailure ? rotated.Error.Message : string.Empty);
        var newSecret = rotated.Value.Secret.Reveal();
        newSecret.Should().NotBe(oldSecret);
        // Keycloak 26.8 answers a wrong client secret with 401 and unauthorized_client (RFC 6749 allows invalid_client too).
        var refused = await _keycloak.TokenStatusAsync(clientId, oldSecret);
        refused.Status.Should().Be(HttpStatusCode.Unauthorized);
        refused.Error.Should().BeOneOf("invalid_client", "unauthorized_client");
        (await _keycloak.TokenStatusAsync(clientId, newSecret)).Should().Be((HttpStatusCode.OK, null));
    }

    [Fact]
    public async Task A_token_issued_before_the_revoke_keeps_a_future_exp_while_new_tokens_are_refused()
    {
        var tenant = new FixedTenant(Guid.NewGuid());
        var clientId = CredentialClientId.Generate();
        var created = await _keycloak.Manager.CreateAsync(tenant.TenantId, clientId, "ERP", CancellationToken.None);
        var secret = created.Value.Secret.Reveal();
        var token = await _keycloak.TokenAsync(clientId, secret);

        var revoked = await new RevokeApiCredentialHandler(tenant, _keycloak.Manager, NoopAudit.For(tenant))
            .Handle(new RevokeApiCredentialCommand(clientId), CancellationToken.None);

        revoked.IsSuccess.Should().BeTrue(revoked.IsFailure ? revoked.Error.Message : string.Empty);
        (await _keycloak.TokenStatusAsync(clientId, secret)).Status.Should().Be(HttpStatusCode.Unauthorized);
        // The Api validates the JWT locally (signature, exp, 30 s skew): the token already issued stays valid until
        // exp, so the window after a revoke is at most 300 s + 30 s.
        var claims = KeycloakTestClient.ClaimsOf(token);
        var exp = DateTimeOffset.FromUnixTimeSeconds(claims["exp"]!.GetValue<long>());
        exp.Should().BeAfter(DateTimeOffset.UtcNow, "the token was issued moments ago and has not expired");
        (claims["exp"]!.GetValue<long>() - claims["iat"]!.GetValue<long>()).Should().Be(300);
        (await new RevokeApiCredentialHandler(tenant, _keycloak.Manager, NoopAudit.For(tenant))
            .Handle(new RevokeApiCredentialCommand(clientId), CancellationToken.None)).Error.Kind.Should().Be(ErrorKind.NotFound);
    }

    private sealed class FixedTenant(Guid tenantId) : ITenantContext
    {
        public Guid TenantId { get; } = tenantId;

        public bool TryGetTenantId(out Guid id)
        {
            id = TenantId;
            return true;
        }
    }
}
