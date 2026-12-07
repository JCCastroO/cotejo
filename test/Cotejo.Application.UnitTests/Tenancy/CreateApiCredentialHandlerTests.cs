using Cotejo.Application.Abstractions.Messaging;
using Cotejo.Application.Abstractions.MultiTenancy;
using Cotejo.Application.Abstractions.Persistence;
using Cotejo.Application.Tenancy;
using Cotejo.Application.Tenancy.ApiCredentials;
using Cotejo.Application.Tenancy.IntegrationEvents;
using Cotejo.Domain.Results;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Testing;

namespace Cotejo.Application.UnitTests.Tenancy;

/// <summary>
/// Issue #131, ADR-0013 sections 5 and 7: label, limit, the requested/completed events around the identity
/// provider call, and the rule that no transaction is open during that call.
/// </summary>
public sealed class CreateApiCredentialHandlerTests
{
    private const string Subject = "7c1d5a52-0c9e-4f0e-9d2b-3a6f1e8b4c10";
    private const string PlantedLabel = "Planted label 7731";
    private const string PlantedSecret = "planted-secret-c0ffee-91";
    private static readonly Guid TenantId = Guid.Parse("00000000-5eed-0000-0000-000000000001");

    private readonly List<string> _journal = [];
    private readonly Fixture _fixture;

    public CreateApiCredentialHandlerTests() => _fixture = new Fixture(_journal);

    [Fact]
    public async Task Create_commits_requested_then_calls_the_provider_then_commits_completed_succeeded()
    {
        var result = await _fixture.Handler().Handle(Command(), CancellationToken.None);

        result.IsSuccess.Should().BeTrue();
        result.Value.Secret.Reveal().Should().Be(PlantedSecret);
        _journal.Should().Equal("enqueue:requested", "commit", "provider:list", "provider:create", "enqueue:completed", "commit");
        var requested = _fixture.Outbox.Events.OfType<ApiCredentialOperationRequested>().Single();
        var completed = _fixture.Outbox.Events.OfType<ApiCredentialOperationCompleted>().Single();
        completed.OperationId.Should().Be(requested.OperationId);
        completed.Outcome.Should().Be(ApiCredentialOutcomes.Succeeded);
        completed.ErrorCode.Should().BeNull();
        requested.TenantId.Should().Be(TenantId);
        requested.ClientId.Should().Be(result.Value.ClientId);
        requested.Action.Should().Be(ApiCredentialActions.Create);
        requested.ActorSubject.Should().Be(Subject);
    }

    [Fact]
    public async Task No_unit_of_work_is_open_while_the_provider_is_called()
    {
        await _fixture.Handler().Handle(Command(), CancellationToken.None);

        // CommitAsync is a complete, short unit: nothing is pending when the provider runs.
        _fixture.Clients.StagedWhenCalled.Should().OnlyContain(staged => staged == 0);
    }

    [Fact]
    public async Task Events_never_carry_the_secret_or_the_label()
    {
        await _fixture.Handler().Handle(Command(), CancellationToken.None);

        var text = string.Join(' ', _fixture.Outbox.Events.Select(e => System.Text.Json.JsonSerializer.Serialize(e, e.GetType())));
        text.Should().NotContain(PlantedSecret).And.NotContain(PlantedLabel);
    }

    [Fact]
    public async Task The_tenant_comes_from_the_tenant_context_only()
    {
        await _fixture.Handler().Handle(Command(), CancellationToken.None);

        _fixture.Clients.TenantIds.Should().OnlyContain(id => id == TenantId);
    }

    [Fact]
    public async Task An_invalid_label_fails_with_Validation_before_any_commit_or_provider_call()
    {
        var result = await _fixture.Handler().Handle(Command("bad/label"), CancellationToken.None);

        result.Error.Kind.Should().Be(ErrorKind.Validation);
        _journal.Should().BeEmpty();
    }

    [Fact]
    public async Task At_the_limit_create_fails_with_Conflict_and_records_a_failed_completion()
    {
        _fixture.Clients.Existing = Enumerable.Range(0, 3)
            .Select(i => new CredentialSummary(CredentialClientId.Generate(), $"c{i}", null)).ToList();

        var result = await _fixture.Handler(maxPerTenant: 3).Handle(Command(), CancellationToken.None);

        result.Error.Kind.Should().Be(ErrorKind.Conflict);
        result.Error.Code.Should().Be("api_credentials.limit_reached");
        _journal.Should().NotContain("provider:create");
        var completed = _fixture.Outbox.Events.OfType<ApiCredentialOperationCompleted>().Single();
        completed.Outcome.Should().Be(ApiCredentialOutcomes.Failed);
        completed.ErrorCode.Should().Be("api_credentials.limit_reached");
    }

    [Fact]
    public async Task One_below_the_limit_create_succeeds()
    {
        _fixture.Clients.Existing = Enumerable.Range(0, 2)
            .Select(i => new CredentialSummary(CredentialClientId.Generate(), $"c{i}", null)).ToList();

        var result = await _fixture.Handler(maxPerTenant: 3).Handle(Command(), CancellationToken.None);

        result.IsSuccess.Should().BeTrue();
    }

    [Fact]
    public async Task A_provider_failure_is_returned_as_is_and_recorded_as_failed()
    {
        _fixture.Clients.CreateFailure = Error.Unavailable("identity.unavailable", "down");

        var result = await _fixture.Handler().Handle(Command(), CancellationToken.None);

        result.Error.Kind.Should().Be(ErrorKind.Unavailable);
        _fixture.Outbox.Events.OfType<ApiCredentialOperationCompleted>().Single().ErrorCode.Should().Be("identity.unavailable");
    }

    [Fact]
    public async Task When_the_first_commit_fails_the_exception_escapes_and_the_provider_is_never_called()
    {
        _fixture.UnitOfWork.FailOnCommit = 1;

        var act = async () => await _fixture.Handler().Handle(Command(), CancellationToken.None);

        await act.Should().ThrowAsync<InvalidOperationException>();
        _journal.Should().NotContain(entry => entry.StartsWith("provider:", StringComparison.Ordinal));
    }

    [Fact]
    public async Task When_the_second_commit_fails_the_credential_is_still_returned_and_one_Error_is_logged_without_secret_or_label()
    {
        _fixture.UnitOfWork.FailOnCommit = 2;

        var result = await _fixture.Handler().Handle(Command(), CancellationToken.None);

        result.IsSuccess.Should().BeTrue();
        result.Value.Secret.Reveal().Should().Be(PlantedSecret);
        var entry = _fixture.Logger.Collector.GetSnapshot().Should().ContainSingle(r => r.Level == LogLevel.Error).Subject;
        entry.Message.Should().Contain(result.Value.ClientId).And.NotContain(PlantedSecret).And.NotContain(PlantedLabel)
            .And.NotContain(TenantId.ToString("D"));
    }

    private static CreateApiCredentialCommand Command(string label = PlantedLabel) => new(label, Subject, "user");

    private sealed class Fixture
    {
        public Fixture(List<string> journal)
        {
            Outbox = new RecordingOutbox(journal);
            UnitOfWork = new RecordingUnitOfWork(journal, Outbox);
            Clients = new FakeClients(journal, Outbox);
        }

        public RecordingOutbox Outbox { get; }

        public RecordingUnitOfWork UnitOfWork { get; }

        public FakeClients Clients { get; }

        public FakeLogger<CreateApiCredentialHandler> Logger { get; } = new();

        public CreateApiCredentialHandler Handler(int maxPerTenant = 10) =>
            new(new FixedTenant(), Clients, Outbox, UnitOfWork, new ApiCredentialLimit(maxPerTenant), TimeProvider.System, Logger);
    }

    private sealed class FixedTenant : ITenantContext
    {
        public Guid TenantId => CreateApiCredentialHandlerTests.TenantId;

        public bool TryGetTenantId(out Guid tenantId)
        {
            tenantId = TenantId;
            return true;
        }
    }

    private sealed class RecordingOutbox(List<string> journal) : IOutbox
    {
        public List<IIntegrationEvent> Events { get; } = [];

        public int Staged { get; set; }

        public void Enqueue(IIntegrationEvent evt, string aggregateType, Guid aggregateId)
        {
            Events.Add(evt);
            Staged++;
            journal.Add(evt is ApiCredentialOperationRequested ? "enqueue:requested" : "enqueue:completed");
        }
    }

    private sealed class RecordingUnitOfWork(List<string> journal, RecordingOutbox outbox) : IUnitOfWork
    {
        private int _commits;

        public int FailOnCommit { get; set; }

        public Task CommitAsync(CancellationToken cancellationToken)
        {
            _commits++;
            journal.Add("commit");
            if (_commits == FailOnCommit)
            {
                throw new InvalidOperationException("commit failed");
            }

            outbox.Staged = 0;
            return Task.CompletedTask;
        }
    }

    private sealed class FakeClients(List<string> journal, RecordingOutbox outbox) : ITenantClientManager
    {
        public List<CredentialSummary> Existing { get; set; } = [];

        public Error? CreateFailure { get; set; }

        public List<int> StagedWhenCalled { get; } = [];

        public List<Guid> TenantIds { get; } = [];

        public Task<Result<IssuedCredential>> CreateAsync(Guid tenantId, string clientId, string label, CancellationToken cancellationToken)
        {
            journal.Add("provider:create");
            StagedWhenCalled.Add(outbox.Staged);
            TenantIds.Add(tenantId);
            return Task.FromResult(CreateFailure is { } failure
                ? Result<IssuedCredential>.Failure(failure)
                : Result<IssuedCredential>.Success(
                    new IssuedCredential(clientId, new ClientSecret(PlantedSecret), DateTimeOffset.UtcNow)));
        }

        public Task<Result<IReadOnlyList<CredentialSummary>>> ListAsync(Guid tenantId, CancellationToken cancellationToken)
        {
            journal.Add("provider:list");
            StagedWhenCalled.Add(outbox.Staged);
            TenantIds.Add(tenantId);
            return Task.FromResult(Result<IReadOnlyList<CredentialSummary>>.Success(Existing));
        }
    }
}
