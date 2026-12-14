using Cotejo.Application.Abstractions.MultiTenancy;
using Cotejo.Application.Tenancy;
using Cotejo.Application.Tenancy.ApiCredentials;
using Cotejo.Domain.Results;

namespace Cotejo.Application.UnitTests.Tenancy;

/// <summary>Issue #132, ADR-0013 section 8: the tenant source, the id check and the pass-through of the rotate and revoke handlers.</summary>
public sealed class RotateRevokeApiCredentialHandlerTests
{
    private static readonly Guid TenantId = Guid.Parse("00000000-5eed-0000-0000-000000000001");
    private readonly FakeClients _clients = new();

    [Fact]
    public async Task Rotate_uses_the_tenant_context_and_returns_the_new_secret()
    {
        var clientId = CredentialClientId.Generate();

        var result = await new RotateApiCredentialHandler(new FixedTenant(), _clients, new AuditHarness().Audit())
            .Handle(new RotateApiCredentialCommand(clientId), CancellationToken.None);

        result.IsSuccess.Should().BeTrue();
        result.Value.Secret.Reveal().Should().Be("planted-rotated-secret");
        _clients.Calls.Should().Equal(("rotate", TenantId, clientId));
    }

    [Fact]
    public async Task Revoke_uses_the_tenant_context()
    {
        var clientId = CredentialClientId.Generate();

        var result = await new RevokeApiCredentialHandler(new FixedTenant(), _clients, new AuditHarness().Audit())
            .Handle(new RevokeApiCredentialCommand(clientId), CancellationToken.None);

        result.IsSuccess.Should().BeTrue();
        _clients.Calls.Should().Equal(("revoke", TenantId, clientId));
    }

    [Theory]
    [InlineData("")]
    [InlineData("cotejo-api")]
    [InlineData("not-a-credential")]
    public async Task A_malformed_id_is_NotFound_without_a_provider_call(string id)
    {
        var rotate = await new RotateApiCredentialHandler(new FixedTenant(), _clients, new AuditHarness().Audit()).Handle(new RotateApiCredentialCommand(id), CancellationToken.None);
        var revoke = await new RevokeApiCredentialHandler(new FixedTenant(), _clients, new AuditHarness().Audit()).Handle(new RevokeApiCredentialCommand(id), CancellationToken.None);

        rotate.Error.Kind.Should().Be(ErrorKind.NotFound);
        revoke.Error.Kind.Should().Be(ErrorKind.NotFound);
        _clients.Calls.Should().BeEmpty();
    }

    [Fact]
    public async Task Provider_failures_are_returned_as_is()
    {
        _clients.Failure = Error.Unavailable("identity.unavailable", "down");
        var clientId = CredentialClientId.Generate();

        var rotate = await new RotateApiCredentialHandler(new FixedTenant(), _clients, new AuditHarness().Audit()).Handle(new RotateApiCredentialCommand(clientId), CancellationToken.None);
        var revoke = await new RevokeApiCredentialHandler(new FixedTenant(), _clients, new AuditHarness().Audit()).Handle(new RevokeApiCredentialCommand(clientId), CancellationToken.None);

        rotate.Error.Code.Should().Be("identity.unavailable");
        revoke.Error.Code.Should().Be("identity.unavailable");
    }

    [Fact]
    public void The_handlers_have_no_database_dependency_so_no_transaction_can_surround_the_provider_call()
    {
        foreach (var type in new[] { typeof(RotateApiCredentialHandler), typeof(RevokeApiCredentialHandler) })
        {
            type.GetConstructors().Single().GetParameters().Select(p => p.ParameterType)
                .Should().BeEquivalentTo([typeof(ITenantContext), typeof(ITenantClientManager), typeof(ApiCredentialAudit)]);
        }
    }

    private sealed class FixedTenant : ITenantContext
    {
        public Guid TenantId => RotateRevokeApiCredentialHandlerTests.TenantId;

        public bool TryGetTenantId(out Guid tenantId)
        {
            tenantId = TenantId;
            return true;
        }
    }

    private sealed class FakeClients : ITenantClientManager
    {
        public List<(string Action, Guid Tenant, string ClientId)> Calls { get; } = [];

        public Error? Failure { get; set; }

        public Task<Result<RotatedCredential>> RotateAsync(Guid tenantId, string clientId, CancellationToken cancellationToken)
        {
            Calls.Add(("rotate", tenantId, clientId));
            return Task.FromResult(Failure is { } failure
                ? Result<RotatedCredential>.Failure(failure)
                : Result<RotatedCredential>.Success(new RotatedCredential(clientId, new ClientSecret("planted-rotated-secret"), DateTimeOffset.UtcNow)));
        }

        public Task<Result> RevokeAsync(Guid tenantId, string clientId, CancellationToken cancellationToken)
        {
            Calls.Add(("revoke", tenantId, clientId));
            return Task.FromResult(Failure is { } failure ? Result.Failure(failure) : Result.Success());
        }

        public Task<Result<IssuedCredential>> CreateAsync(Guid tenantId, string clientId, string label, CancellationToken cancellationToken) =>
            throw new NotSupportedException();

        public Task<Result<IReadOnlyList<CredentialSummary>>> ListAsync(Guid tenantId, CancellationToken cancellationToken) =>
            throw new NotSupportedException();
    }
}
