using System.Diagnostics;
using Cotejo.Application.Abstractions.Messaging;
using Cotejo.Application.Abstractions.Telemetry;
using Cotejo.Application.Audit;
using Cotejo.Application.Tenancy.IntegrationEvents;
using Cotejo.Domain.Abstractions;
using Cotejo.Domain.Audit;
using Cotejo.Domain.Results;
using Microsoft.Extensions.DependencyInjection;

namespace Cotejo.Application.UnitTests.Audit;

/// <summary>
/// Issue #134, ADR-0013 section 7 and ADR-0014 section 8: the Audit consumers map each Tenancy event to an
/// <see cref="AuditEntry"/>, take the trace id from the dispatch activity, and fail on an event that is not auditable.
/// </summary>
public sealed class AuditConsumerUnitTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 14, 12, 0, 0, TimeSpan.Zero);
    private static readonly DateTimeOffset Occurred = new(2026, 12, 14, 11, 0, 0, TimeSpan.Zero);
    private static readonly Guid Tenant = Guid.Parse("00000000-5eed-0000-0000-000000000009");

    private readonly RecordingRepository _repository = new();
    private readonly FixedTime _time = new(Now);

    private CredentialOperationsConsumer Credentials() => new(_repository, _time);

    private TenantOnboardingConsumer Onboarding() => new(_repository, _time);

    [Fact]
    public async Task The_consumer_names_are_the_stable_documented_ones()
    {
        Credentials().ConsumerName.Should().Be("audit.credential-operations");
        Onboarding().ConsumerName.Should().Be("audit.tenant-onboarding");
        await Task.CompletedTask;
    }

    [Fact]
    public async Task A_requested_credential_event_becomes_a_requested_entry_with_the_event_id()
    {
        var evt = new ApiCredentialOperationRequested(EntityId.New(), Occurred, Tenant, EntityId.New(), "rotate", "client-1", "sub-1", "user");

        var result = await Credentials().HandleAsync(evt, CancellationToken.None);

        result.IsSuccess.Should().BeTrue();
        var entry = _repository.Added.Should().ContainSingle().Subject;
        entry.Id.Should().Be(evt.EventId);
        entry.TenantId.Should().Be(Tenant);
        entry.OperationId.Should().Be(evt.OperationId);
        (entry.Category, entry.Phase, entry.Action, entry.ClientId).Should().Be(("api-credential", "requested", "rotate", "client-1"));
        (entry.ActorSubject, entry.ActorPrincipalType, entry.ActorClientId).Should().Be(("sub-1", "user", null));
        (entry.Outcome, entry.ErrorCode).Should().Be((null, null));
        entry.OccurredAt.Should().Be(Occurred);
        entry.RecordedAt.Should().Be(Now);
    }

    [Fact]
    public async Task A_completed_credential_event_keeps_the_outcome_and_error_code()
    {
        var evt = new ApiCredentialOperationCompleted(
            EntityId.New(), Occurred, Tenant, EntityId.New(), "revoke", "client-1", "sub-1", "user", "failed", "credentials.unavailable");

        (await Credentials().HandleAsync(evt, CancellationToken.None)).IsSuccess.Should().BeTrue();

        var entry = _repository.Added.Should().ContainSingle().Subject;
        (entry.Phase, entry.Outcome, entry.ErrorCode).Should().Be(("completed", "failed", "credentials.unavailable"));
    }

    [Fact]
    public async Task Onboarding_events_carry_the_platform_actor_fields_and_no_client_id()
    {
        var operation = EntityId.New();
        var requested = new TenantOnboardingRequested(EntityId.New(), Occurred, Tenant, operation, "platform", "sub-9", "ops-backoffice");
        var completed = new TenantOnboardingCompleted(EntityId.New(), Occurred, Tenant, operation, "platform", "sub-9", "ops-backoffice", "rejected", "onboarding.cnpj_taken");

        (await Onboarding().HandleAsync(requested, CancellationToken.None)).IsSuccess.Should().BeTrue();
        (await Onboarding().HandleAsync(completed, CancellationToken.None)).IsSuccess.Should().BeTrue();

        _repository.Added.Should().HaveCount(2);
        _repository.Added.Should().OnlyContain(e =>
            e.Category == "tenant-onboarding" && e.Action == "onboard" && e.ClientId == null && e.OperationId == operation
            && e.ActorPrincipalType == "platform" && e.ActorSubject == "sub-9" && e.ActorClientId == "ops-backoffice");
        _repository.Added[1].Outcome.Should().Be("rejected");
        _repository.Added[1].ErrorCode.Should().Be("onboarding.cnpj_taken");
    }

    [Fact]
    public async Task The_trace_id_is_the_one_of_the_current_dispatch_activity()
    {
        var evt = new ApiCredentialOperationRequested(EntityId.New(), Occurred, Tenant, EntityId.New(), "create", "client-1", "sub-1", "user");
        using var activity = new Activity("dispatch").SetIdFormat(ActivityIdFormat.W3C).Start();

        await Credentials().HandleAsync(evt, CancellationToken.None);

        _repository.Added.Single().TraceId.Should().Be(activity.TraceId.ToHexString()).And.HaveLength(32);
    }

    [Fact]
    public async Task Without_a_current_activity_the_trace_id_is_empty()
    {
        Activity.Current = null;
        var evt = new ApiCredentialOperationRequested(EntityId.New(), Occurred, Tenant, EntityId.New(), "create", "client-1", "sub-1", "user");

        await Credentials().HandleAsync(evt, CancellationToken.None);

        _repository.Added.Single().TraceId.Should().BeNull();
    }

    [Fact]
    public async Task An_event_that_is_not_auditable_fails_the_delivery_and_writes_nothing_without_echoing_the_actor()
    {
        var evt = new ApiCredentialOperationRequested(EntityId.New(), Occurred, Tenant, EntityId.New(), "create", "client-1", "", "user");

        var result = await Credentials().HandleAsync(evt, CancellationToken.None);

        result.IsFailure.Should().BeTrue();
        result.Error.Code.Should().Be(AuditEntry.InvalidCode);
        result.Error.Kind.Should().Be(ErrorKind.Validation);
        _repository.Added.Should().BeEmpty();
    }

    [Fact]
    public void AddAudit_registers_both_consumers_for_the_four_tenancy_events()
    {
        var services = new ServiceCollection().AddAudit();
        var registry = (IntegrationEventHandlerRegistry)services.Single(d => d.ServiceType == typeof(IntegrationEventHandlerRegistry)).ImplementationInstance!;

        registry.GetHandlerTypes(typeof(ApiCredentialOperationRequested)).Should().Equal(typeof(CredentialOperationsConsumer));
        registry.GetHandlerTypes(typeof(ApiCredentialOperationCompleted)).Should().Equal(typeof(CredentialOperationsConsumer));
        registry.GetHandlerTypes(typeof(TenantOnboardingRequested)).Should().Equal(typeof(TenantOnboardingConsumer));
        registry.GetHandlerTypes(typeof(TenantOnboardingCompleted)).Should().Equal(typeof(TenantOnboardingConsumer));
    }

    [Theory]
    [InlineData(typeof(ApiCredentialOperationRequested))]
    [InlineData(typeof(ApiCredentialOperationCompleted))]
    [InlineData(typeof(TenantOnboardingRequested))]
    [InlineData(typeof(TenantOnboardingCompleted))]
    [InlineData(typeof(AuditOperationView))]
    public void ActorSubject_is_classified_Personal(Type type) =>
        type.GetProperty("ActorSubject")!
            .GetCustomAttributes(typeof(PersonalAttribute), inherit: true)
            .Should().ContainSingle();

    [Fact]
    public void An_unmatched_request_is_viewed_as_unknown_and_a_matched_one_with_its_outcome()
    {
        var requested = AuditEntry.Create(EntityId.New(), Tenant, EntityId.New(), "api-credential", "requested", "create", "c", "user", "s", null, null, null, Occurred, null, Now).Value;
        var completed = AuditEntry.Create(EntityId.New(), Tenant, requested.OperationId, "api-credential", "completed", "create", "c", "user", "s", null, "succeeded", null, Occurred.AddSeconds(1), null, Now).Value;

        AuditOperationView.From(requested, null).Outcome.Should().Be("unknown");
        AuditOperationView.From(requested, completed).Outcome.Should().Be("succeeded");
    }

    private sealed class RecordingRepository : IAuditEntryRepository
    {
        public List<AuditEntry> Added { get; } = [];

        public void Add(AuditEntry entry) => Added.Add(entry);

        public Task<IReadOnlyList<AuditOperationView>> ListOperationsAsync(Guid? tenantId, CancellationToken cancellationToken) =>
            Task.FromResult<IReadOnlyList<AuditOperationView>>([]);
    }

    private sealed class FixedTime(DateTimeOffset now) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => now;
    }
}
