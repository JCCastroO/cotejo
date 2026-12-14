using Cotejo.Application.Abstractions.MultiTenancy;
using Cotejo.Application.Tenancy;
using Cotejo.Application.Tenancy.ApiCredentials;
using Cotejo.Domain.Results;

namespace Cotejo.Application.UnitTests.Tenancy;

/// <summary>Issue #131, ADR-0013 sections 5 and 6: label, limit and the tenant source of the create handler.</summary>
public sealed class CreateApiCredentialHandlerTests
{
    private const string PlantedLabel = "Planted label 7731";
    private const string PlantedSecret = "planted-secret-c0ffee-91";
    private static readonly Guid TenantId = Guid.Parse("00000000-5eed-0000-0000-000000000001");

    private readonly FakeClients _clients = new();

    [Fact]
    public async Task Create_lists_then_creates_at_the_provider_and_returns_the_secret()
    {
        var result = await Handler().Handle(new CreateApiCredentialCommand(PlantedLabel), CancellationToken.None);

        result.IsSuccess.Should().BeTrue();
        result.Value.Secret.Reveal().Should().Be(PlantedSecret);
        CredentialClientId.IsValid(result.Value.ClientId).Should().BeTrue();
        _clients.Journal.Should().Equal("list", "create");
        _clients.CreatedLabel.Should().Be(PlantedLabel);
    }

    [Fact]
    public async Task The_handler_has_no_database_dependency_so_no_transaction_can_surround_the_provider_calls()
    {
        var parameters = typeof(CreateApiCredentialHandler).GetConstructors().Single().GetParameters()
            .Select(p => p.ParameterType).ToList();

        parameters.Should().BeEquivalentTo([typeof(ITenantContext), typeof(ITenantClientManager), typeof(ApiCredentialLimit), typeof(ApiCredentialAudit)]);
        await Task.CompletedTask;
    }

    [Fact]
    public async Task The_tenant_comes_from_the_tenant_context_only()
    {
        await Handler().Handle(new CreateApiCredentialCommand(PlantedLabel), CancellationToken.None);

        _clients.TenantIds.Should().OnlyContain(id => id == TenantId);
    }

    [Fact]
    public async Task An_invalid_label_fails_with_Validation_before_any_provider_call()
    {
        var result = await Handler().Handle(new CreateApiCredentialCommand("bad/label"), CancellationToken.None);

        result.Error.Kind.Should().Be(ErrorKind.Validation);
        _clients.Journal.Should().BeEmpty();
    }

    [Fact]
    public async Task At_the_limit_create_fails_with_Conflict_without_creating()
    {
        _clients.Existing = Enumerable.Range(0, 3)
            .Select(i => new CredentialSummary(CredentialClientId.Generate(), $"c{i}", null)).ToList();

        var result = await Handler(maxPerTenant: 3).Handle(new CreateApiCredentialCommand(PlantedLabel), CancellationToken.None);

        result.Error.Kind.Should().Be(ErrorKind.Conflict);
        result.Error.Code.Should().Be("api_credentials.limit_reached");
        _clients.Journal.Should().Equal("list");
    }

    [Fact]
    public async Task One_below_the_limit_create_succeeds()
    {
        _clients.Existing = Enumerable.Range(0, 2)
            .Select(i => new CredentialSummary(CredentialClientId.Generate(), $"c{i}", null)).ToList();

        var result = await Handler(maxPerTenant: 3).Handle(new CreateApiCredentialCommand(PlantedLabel), CancellationToken.None);

        result.IsSuccess.Should().BeTrue();
    }

    [Fact]
    public async Task A_provider_failure_is_returned_as_is()
    {
        _clients.CreateFailure = Error.Unavailable("identity.unavailable", "down");

        var result = await Handler().Handle(new CreateApiCredentialCommand(PlantedLabel), CancellationToken.None);

        result.Error.Kind.Should().Be(ErrorKind.Unavailable);
        result.Error.Code.Should().Be("identity.unavailable");
    }

    [Fact]
    public async Task A_list_failure_stops_before_create()
    {
        _clients.ListFailure = Error.Unavailable("identity.unavailable", "down");

        var result = await Handler().Handle(new CreateApiCredentialCommand(PlantedLabel), CancellationToken.None);

        result.Error.Kind.Should().Be(ErrorKind.Unavailable);
        _clients.Journal.Should().Equal("list");
    }

    private CreateApiCredentialHandler Handler(int maxPerTenant = 10) =>
        new(new FixedTenant(), _clients, new ApiCredentialLimit(maxPerTenant), new AuditHarness().Audit());

    private sealed class FixedTenant : ITenantContext
    {
        public Guid TenantId => CreateApiCredentialHandlerTests.TenantId;

        public bool TryGetTenantId(out Guid tenantId)
        {
            tenantId = TenantId;
            return true;
        }
    }

    private sealed class FakeClients : ITenantClientManager
    {
        public List<string> Journal { get; } = [];

        public List<CredentialSummary> Existing { get; set; } = [];

        public Error? CreateFailure { get; set; }

        public Error? ListFailure { get; set; }

        public List<Guid> TenantIds { get; } = [];

        public string? CreatedLabel { get; private set; }

        public Task<Result<IssuedCredential>> CreateAsync(Guid tenantId, string clientId, string label, CancellationToken cancellationToken)
        {
            Journal.Add("create");
            TenantIds.Add(tenantId);
            CreatedLabel = label;
            return Task.FromResult(CreateFailure is { } failure
                ? Result<IssuedCredential>.Failure(failure)
                : Result<IssuedCredential>.Success(
                    new IssuedCredential(clientId, new ClientSecret(PlantedSecret), DateTimeOffset.UtcNow)));
        }

        public Task<Result<RotatedCredential>> RotateAsync(Guid tenantId, string clientId, CancellationToken cancellationToken) =>
            throw new NotSupportedException();

        public Task<Result> RevokeAsync(Guid tenantId, string clientId, CancellationToken cancellationToken) =>
            throw new NotSupportedException();

        public Task<Result<IReadOnlyList<CredentialSummary>>> ListAsync(Guid tenantId, CancellationToken cancellationToken)
        {
            Journal.Add("list");
            TenantIds.Add(tenantId);
            return Task.FromResult(ListFailure is { } failure
                ? Result<IReadOnlyList<CredentialSummary>>.Failure(failure)
                : Result<IReadOnlyList<CredentialSummary>>.Success(Existing));
        }
    }
}
