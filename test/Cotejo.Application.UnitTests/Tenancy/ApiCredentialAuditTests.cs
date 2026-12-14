using System.Text.Json;
using Cotejo.Application.Abstractions.MultiTenancy;
using Cotejo.Application.Tenancy;
using Cotejo.Application.Tenancy.ApiCredentials;
using Cotejo.Application.Tenancy.IntegrationEvents;
using Cotejo.Domain.Results;
using Microsoft.Extensions.Logging;

namespace Cotejo.Application.UnitTests.Tenancy;

/// <summary>
/// Issue #133, ADR-0013 section 7 and ADR-0008 section 8: the requested and completed events of create, rotate and
/// revoke, their order against the provider call, their payload, and the two failure behaviours.
/// </summary>
public sealed class ApiCredentialAuditTests
{
    private const string PlantedLabel = "Planted label 7731";
    private const string PlantedSecret = "planted-secret-c0ffee-91";

    private readonly AuditHarness _harness = new();
    private readonly JournalClients _clients;

    public ApiCredentialAuditTests() => _clients = new JournalClients(_harness.Journal);

    [Fact]
    public async Task Create_commits_requested_then_calls_the_provider_then_commits_completed()
    {
        var result = await CreateHandler().Handle(new CreateApiCredentialCommand(PlantedLabel), CancellationToken.None);

        result.IsSuccess.Should().BeTrue();
        _harness.Journal.Should().Equal("list", "stage:requested", "commit1", "create", "stage:completed", "commit2");
        var (requested, completed) = Pair();
        requested.Action.Should().Be("create");
        requested.ClientId.Should().Be(result.Value.ClientId);
        completed.Outcome.Should().Be("succeeded");
        completed.ErrorCode.Should().BeNull();
        completed.OperationId.Should().Be(requested.OperationId);
    }

    [Fact]
    public async Task Rotate_commits_requested_then_calls_the_provider_then_commits_completed()
    {
        var clientId = CredentialClientId.Generate();

        var result = await new RotateApiCredentialHandler(new FixedTenant(), _clients, _harness.Audit())
            .Handle(new RotateApiCredentialCommand(clientId), CancellationToken.None);

        result.IsSuccess.Should().BeTrue();
        _harness.Journal.Should().Equal("stage:requested", "commit1", "rotate", "stage:completed", "commit2");
        var (requested, completed) = Pair();
        (requested.Action, requested.ClientId).Should().Be(("rotate", clientId));
        completed.Outcome.Should().Be("succeeded");
    }

    [Fact]
    public async Task Revoke_commits_requested_then_calls_the_provider_then_commits_completed()
    {
        var clientId = CredentialClientId.Generate();

        var result = await new RevokeApiCredentialHandler(new FixedTenant(), _clients, _harness.Audit())
            .Handle(new RevokeApiCredentialCommand(clientId), CancellationToken.None);

        result.IsSuccess.Should().BeTrue();
        _harness.Journal.Should().Equal("stage:requested", "commit1", "revoke", "stage:completed", "commit2");
        var (requested, completed) = Pair();
        (requested.Action, requested.ClientId).Should().Be(("revoke", clientId));
        completed.Outcome.Should().Be("succeeded");
    }

    [Fact]
    public async Task Events_carry_tenant_actor_client_action_outcome_and_utc_time()
    {
        var clientId = CredentialClientId.Generate();

        await new RevokeApiCredentialHandler(new FixedTenant(), _clients, _harness.Audit(ActorKind.User))
            .Handle(new RevokeApiCredentialCommand(clientId), CancellationToken.None);

        var (requested, completed) = Pair();
        foreach (var evt in new (Guid Tenant, string Subject, string PrincipalType, DateTimeOffset At)[]
        {
            (requested.TenantId, requested.ActorSubject, requested.ActorPrincipalType, requested.OccurredAt),
            (completed.TenantId, completed.ActorSubject, completed.ActorPrincipalType, completed.OccurredAt),
        })
        {
            evt.Tenant.Should().Be(AuditHarness.TenantId);
            evt.Subject.Should().Be(AuditHarness.ActorSubject);
            evt.PrincipalType.Should().Be("user");
            evt.At.Should().Be(_harness.Clock.GetUtcNow());
            evt.At.Offset.Should().Be(TimeSpan.Zero);
        }

        requested.EventId.Should().NotBe(completed.EventId);
    }

    [Fact]
    public async Task The_event_names_follow_ADR_0008_section_8()
    {
        await new RevokeApiCredentialHandler(new FixedTenant(), _clients, _harness.Audit())
            .Handle(new RevokeApiCredentialCommand(CredentialClientId.Generate()), CancellationToken.None);

        var names = _harness.Committed.Select(e => _harness.Registry.Serialize(e).Type);
        names.Should().Equal(
            "tenancy.api-credential-operation-requested.v1",
            "tenancy.api-credential-operation-completed.v1");
    }

    [Fact]
    public async Task The_module_registers_both_events_under_their_names()
    {
        var services = new Microsoft.Extensions.DependencyInjection.ServiceCollection();
        services.AddTenancy();
        var provider = Microsoft.Extensions.DependencyInjection.ServiceCollectionContainerBuilderExtensions
            .BuildServiceProvider(services);
        var registry = (Cotejo.Application.Abstractions.Messaging.IntegrationEventRegistry)provider
            .GetService(typeof(Cotejo.Application.Abstractions.Messaging.IntegrationEventRegistry))!;

        registry.TryGetType("tenancy.api-credential-operation-requested.v1", out var requested).Should().BeTrue();
        registry.TryGetType("tenancy.api-credential-operation-completed.v1", out var completed).Should().BeTrue();
        requested.Should().Be(typeof(ApiCredentialOperationRequested));
        completed.Should().Be(typeof(ApiCredentialOperationCompleted));
        await Task.CompletedTask;
    }

    [Fact]
    public async Task No_event_carries_a_secret_a_token_or_the_label()
    {
        await CreateHandler().Handle(new CreateApiCredentialCommand(PlantedLabel), CancellationToken.None);
        _clients.Failure = Error.Unavailable("identity.unavailable", "down");
        await new RotateApiCredentialHandler(new FixedTenant(), _clients, _harness.Audit())
            .Handle(new RotateApiCredentialCommand(CredentialClientId.Generate()), CancellationToken.None);

        var payloads = _harness.CommittedPayloads.ToList();
        payloads.Should().HaveCount(4);
        foreach (var payload in payloads)
        {
            payload.Should().NotContain(PlantedLabel).And.NotContain(PlantedSecret).And.NotContain("planted-rotated-secret");
            var names = JsonDocument.Parse(payload).RootElement.EnumerateObject().Select(p => p.Name).ToList();
            names.Should().NotContain(["secret", "clientSecret", "token", "label", "name"]);
        }
    }

    [Fact]
    public async Task If_the_requested_write_fails_the_provider_is_never_called_and_the_request_fails()
    {
        _harness.UnitOfWork.FailAll = true;

        var create = await CreateHandler().Handle(new CreateApiCredentialCommand(PlantedLabel), CancellationToken.None);
        var rotate = await new RotateApiCredentialHandler(new FixedTenant(), _clients, _harness.Audit())
            .Handle(new RotateApiCredentialCommand(CredentialClientId.Generate()), CancellationToken.None);

        create.Error.Kind.Should().Be(ErrorKind.Unexpected);
        create.Error.Code.Should().Be(ApiCredentialAudit.AuditUnavailableCode);
        rotate.Error.Kind.Should().Be(ErrorKind.Unexpected);
        _harness.Journal.Should().NotContain(["create", "rotate", "revoke"]);
    }

    [Fact]
    public async Task If_the_requested_event_cannot_be_staged_the_provider_is_never_called()
    {
        _harness.Outbox.EnqueueFailure = new InvalidOperationException("no tenant");

        var result = await new RevokeApiCredentialHandler(new FixedTenant(), _clients, _harness.Audit())
            .Handle(new RevokeApiCredentialCommand(CredentialClientId.Generate()), CancellationToken.None);

        result.Error.Code.Should().Be(ApiCredentialAudit.AuditUnavailableCode);
        _harness.Journal.Should().BeEmpty();
    }

    [Fact]
    public async Task If_the_provider_fails_a_failed_completion_with_the_error_code_is_written()
    {
        _clients.Failure = Error.Unavailable("identity.unavailable", "down");
        var clientId = CredentialClientId.Generate();

        var result = await new RotateApiCredentialHandler(new FixedTenant(), _clients, _harness.Audit())
            .Handle(new RotateApiCredentialCommand(clientId), CancellationToken.None);

        result.Error.Code.Should().Be("identity.unavailable");
        _harness.Journal.Should().Equal("stage:requested", "commit1", "rotate", "stage:completed", "commit2");
        var (_, completed) = Pair();
        completed.Outcome.Should().Be("failed");
        completed.ErrorCode.Should().Be("identity.unavailable");
        completed.ClientId.Should().Be(clientId);
    }

    [Fact]
    public async Task A_provider_NotFound_is_audited_as_a_failed_completion()
    {
        _clients.Failure = Error.NotFound("api_credentials.not_found", "nope");

        await new RevokeApiCredentialHandler(new FixedTenant(), _clients, _harness.Audit())
            .Handle(new RevokeApiCredentialCommand(CredentialClientId.Generate()), CancellationToken.None);

        Pair().Completed.ErrorCode.Should().Be("api_credentials.not_found");
    }

    [Fact]
    public async Task If_the_provider_succeeds_but_the_completed_write_fails_the_response_succeeds_with_one_safe_Error_log()
    {
        _harness.UnitOfWork.FailingCommits.Add(2);

        var result = await CreateHandler().Handle(new CreateApiCredentialCommand(PlantedLabel), CancellationToken.None);

        result.IsSuccess.Should().BeTrue();
        result.Value.Secret.Reveal().Should().Be(PlantedSecret);
        var records = _harness.Logger.Collector.GetSnapshot();
        var error = records.Should().ContainSingle(r => r.Level == LogLevel.Error).Subject;
        records.Should().HaveCount(1);
        error.Exception.Should().BeNull();
        var requested = _harness.Committed.OfType<ApiCredentialOperationRequested>().Single();
        error.Message.Should().Contain(requested.OperationId.ToString()).And.Contain(result.Value.ClientId).And.Contain("create");
        error.Message.Should().NotContain(PlantedSecret).And.NotContain(PlantedLabel)
            .And.NotContain(AuditHarness.ActorSubject).And.NotContain(AuditHarness.TenantId.ToString())
            .And.NotContain("planted db failure").And.NotContain("99-planted");
        // Only the operation id, the action and the client id are structured state.
        error.StructuredState!.Select(p => p.Key).Where(k => k != "{OriginalFormat}")
            .Should().BeEquivalentTo(["OperationId", "Action", "ClientId"]);
    }

    [Fact]
    public async Task If_the_requested_write_fails_one_safe_Error_is_logged()
    {
        _harness.UnitOfWork.FailingCommits.Add(1);

        await new RevokeApiCredentialHandler(new FixedTenant(), _clients, _harness.Audit())
            .Handle(new RevokeApiCredentialCommand(CredentialClientId.Generate()), CancellationToken.None);

        var record = _harness.Logger.Collector.GetSnapshot().Should().ContainSingle().Subject;
        record.Level.Should().Be(LogLevel.Error);
        record.Message.Should().NotContain(AuditHarness.ActorSubject).And.NotContain("99-planted");
    }

    [Fact]
    public async Task Rejected_requests_call_no_mutation_and_write_no_event()
    {
        await CreateHandler().Handle(new CreateApiCredentialCommand("bad/label"), CancellationToken.None);
        await new RotateApiCredentialHandler(new FixedTenant(), _clients, _harness.Audit())
            .Handle(new RotateApiCredentialCommand("not-a-credential"), CancellationToken.None);
        await new RevokeApiCredentialHandler(new FixedTenant(), _clients, _harness.Audit())
            .Handle(new RevokeApiCredentialCommand(""), CancellationToken.None);

        _harness.Journal.Should().BeEmpty();
    }

    [Fact]
    public async Task At_the_limit_create_writes_no_event()
    {
        _clients.Existing = [new CredentialSummary(CredentialClientId.Generate(), "c", null)];

        await new CreateApiCredentialHandler(new FixedTenant(), _clients, new ApiCredentialLimit(1), _harness.Audit())
            .Handle(new CreateApiCredentialCommand(PlantedLabel), CancellationToken.None);

        _harness.Journal.Should().Equal("list");
    }

    private CreateApiCredentialHandler CreateHandler() =>
        new(new FixedTenant(), _clients, new ApiCredentialLimit(10), _harness.Audit());

    private (ApiCredentialOperationRequested Requested, ApiCredentialOperationCompleted Completed) Pair() =>
        (_harness.Committed.OfType<ApiCredentialOperationRequested>().Single(),
            _harness.Committed.OfType<ApiCredentialOperationCompleted>().Single());

    private sealed class FixedTenant : ITenantContext
    {
        public Guid TenantId => AuditHarness.TenantId;

        public bool TryGetTenantId(out Guid tenantId)
        {
            tenantId = TenantId;
            return true;
        }
    }

    private sealed class JournalClients(List<string> journal) : ITenantClientManager
    {
        public Error? Failure { get; set; }

        public List<CredentialSummary> Existing { get; set; } = [];

        public Task<Result<IssuedCredential>> CreateAsync(Guid tenantId, string clientId, string label, CancellationToken cancellationToken)
        {
            journal.Add("create");
            return Task.FromResult(Failure is { } failure
                ? Result<IssuedCredential>.Failure(failure)
                : Result<IssuedCredential>.Success(new IssuedCredential(clientId, new ClientSecret(PlantedSecret), DateTimeOffset.UtcNow)));
        }

        public Task<Result<IReadOnlyList<CredentialSummary>>> ListAsync(Guid tenantId, CancellationToken cancellationToken)
        {
            journal.Add("list");
            return Task.FromResult(Result<IReadOnlyList<CredentialSummary>>.Success(Existing));
        }

        public Task<Result<RotatedCredential>> RotateAsync(Guid tenantId, string clientId, CancellationToken cancellationToken)
        {
            journal.Add("rotate");
            return Task.FromResult(Failure is { } failure
                ? Result<RotatedCredential>.Failure(failure)
                : Result<RotatedCredential>.Success(new RotatedCredential(clientId, new ClientSecret("planted-rotated-secret"), DateTimeOffset.UtcNow)));
        }

        public Task<Result> RevokeAsync(Guid tenantId, string clientId, CancellationToken cancellationToken)
        {
            journal.Add("revoke");
            return Task.FromResult(Failure is { } failure ? Result.Failure(failure) : Result.Success());
        }
    }
}
