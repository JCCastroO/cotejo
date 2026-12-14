using Cotejo.Application.Abstractions.Messaging;
using Cotejo.Application.Abstractions.Persistence;
using Cotejo.Application.Tenancy;
using Cotejo.Application.Tenancy.IntegrationEvents;
using Cotejo.Application.Tenancy.Onboarding;
using Cotejo.Application.Tenancy.Platform;
using Cotejo.Domain.Results;
using Cotejo.Domain.Tenancy;
using Microsoft.Extensions.DependencyInjection;

namespace Cotejo.Application.UnitTests.Tenancy;

/// <summary>
/// Issue #144, ADR-0014 sections 5 and 8: the order of the five steps, the idempotency and CNPJ rules, the rejection
/// records, the audit events and the absence of compensation, over an in-memory world. The same flow on PostgreSQL, with
/// fault injection and the CNPJ race, is in <c>Cotejo.Data.IntegrationTests</c>.
/// </summary>
public sealed class OnboardTenantHandlerTests
{
    private readonly OnboardingHarness _world = new();

    [Fact]
    public async Task The_steps_run_in_order_with_the_idempotency_check_then_the_CNPJ_check_before_any_provider_call()
    {
        var result = await _world.SendAsync();

        result.IsSuccess.Should().BeTrue();
        _world.Journal.Should().Equal(
            "find-request", "find-cnpj", "commit", // idempotency, CNPJ, transaction 1
            "kc:create", "commit", // step 2, user id stored
            "kc:assign", // step 3
            "kc:invite", "commit", // step 4, invite_sent_at stored
            "commit"); // transaction 2
    }

    [Fact]
    public async Task A_successful_onboarding_leaves_one_active_tenant_one_completed_request_and_the_three_events()
    {
        var result = await _world.SendAsync();

        result.Value.Replayed.Should().BeFalse();
        var tenant = _world.Tenants.Should().ContainSingle().Subject;
        tenant.Status.Should().Be(TenantStatus.Active);
        tenant.Id.Should().Be(result.Value.TenantId);
        tenant.LegalName.Should().Be(OnboardingHarness.LegalName);
        tenant.Cnpj.Value.Should().Be(OnboardingHarness.CnpjDigits);
        var request = _world.Requests.Should().ContainSingle().Subject;
        request.Status.Should().Be(OnboardingRequestStatus.Completed);
        request.InviteSentAt.Should().NotBeNull();
        request.KeycloakUserId.Should().Be("kc-user-1");
        _world.Provisioner.Invites.Should().Be(1);
        _world.Committed.Select(e => e.GetType()).Should().BeEquivalentTo(
            [typeof(TenantOnboardingRequested), typeof(TenantOnboarded), typeof(TenantOnboardingCompleted)]);
    }

    [Fact]
    public async Task The_events_carry_the_actor_type_sub_client_id_and_the_new_tenant_id()
    {
        var result = await _world.SendAsync();

        var requested = _world.Single<TenantOnboardingRequested>();
        var completed = _world.Single<TenantOnboardingCompleted>();
        var onboarded = _world.Single<TenantOnboarded>();
        foreach (var evt in new[] { requested.TenantId, completed.TenantId, onboarded.TenantId })
        {
            evt.Should().Be(result.Value.TenantId);
        }

        requested.ActorPrincipalType.Should().Be("platform");
        requested.ActorSubject.Should().Be(OnboardingHarness.Subject);
        requested.ActorClientId.Should().Be(OnboardingHarness.Caller);
        requested.OperationId.Should().Be(_world.Requests.Single().Id);
        completed.OperationId.Should().Be(requested.OperationId);
        completed.Outcome.Should().Be("succeeded");
        completed.ErrorCode.Should().BeNull();
        (completed.ActorPrincipalType, completed.ActorSubject, completed.ActorClientId)
            .Should().Be(("platform", OnboardingHarness.Subject, OnboardingHarness.Caller));
        onboarded.Status.Should().Be("active");
    }

    [Fact]
    public async Task Events_and_logs_never_carry_the_CNPJ_legal_name_email_names_or_key()
    {
        await _world.SendAsync();
        await _world.SendAsync(OnboardingHarness.Command(key: "other-key", cnpj: OnboardingHarness.CnpjMasked)); // cnpj_taken
        _world.Provisioner.FailNext("assign", Error.Unavailable("identity.unavailable", "down"));
        await _world.SendAsync(OnboardingHarness.Command(key: "third", cnpj: "00.000.000/0001-91", email: "third@example.test"));

        var planted = new[]
        {
            OnboardingHarness.CnpjDigits, OnboardingHarness.CnpjMasked, OnboardingHarness.LegalName, OnboardingHarness.Email,
            OnboardingHarness.Email.ToLowerInvariant(), OnboardingHarness.FirstName, OnboardingHarness.LastName,
            OnboardingHarness.Key, "other-key", "third",
        };
        var observable = _world.CommittedPayloads
            .Concat(_world.Logger.Collector.GetSnapshot().Select(r => r.Message + string.Join(' ', r.StructuredState?.Select(p => p.Value) ?? [])))
            .ToList();
        observable.Should().NotBeEmpty();
        foreach (var text in observable)
        {
            text.Should().NotContainAny(planted);
        }

        OnboardingHarness.Command().ToString().Should().NotContainAny(planted);
    }

    [Fact]
    public async Task A_taken_CNPJ_is_rejected_without_any_identity_provider_call_and_recorded()
    {
        var first = await _world.SendAsync();
        var callsBefore = _world.Provisioner.Calls;

        var second = await _world.SendAsync(OnboardingHarness.Command(key: "second-key", email: "other@example.test"));

        second.Error.Should().BeEquivalentTo(OnboardingErrors.CnpjTaken);
        second.Error.Kind.Should().Be(ErrorKind.Conflict);
        second.Error.Message.Should().NotContainAny(OnboardingHarness.CnpjDigits, OnboardingHarness.CnpjMasked);
        _world.Provisioner.Calls.Should().Be(callsBefore, "a taken CNPJ never triggers an Admin API call");
        _world.Tenants.Should().ContainSingle().Which.Id.Should().Be(first.Value.TenantId);
        var rejected = _world.Requests.Single(r => r.IdempotencyKey == "second-key");
        rejected.Status.Should().Be(OnboardingRequestStatus.Rejected);
        rejected.LastErrorCode.Should().Be("onboarding.cnpj_taken");
        rejected.TenantId.Should().NotBe(first.Value.TenantId);

        var requested = _world.Committed.OfType<TenantOnboardingRequested>().Single(e => e.OperationId == rejected.Id);
        var completed = _world.Committed.OfType<TenantOnboardingCompleted>().Single(e => e.OperationId == rejected.Id);
        requested.TenantId.Should().Be(rejected.TenantId);
        completed.TenantId.Should().Be(rejected.TenantId);
        (completed.Outcome, completed.ErrorCode).Should().Be(("rejected", "onboarding.cnpj_taken"));
        _world.Committed.OfType<TenantOnboarded>().Should().ContainSingle("only the first call onboarded a tenant");
    }

    [Fact]
    public async Task A_rejected_request_is_replayed_on_the_same_key_without_new_rows_events_or_calls()
    {
        await _world.SendAsync();
        await _world.SendAsync(OnboardingHarness.Command(key: "second-key", email: "other@example.test"));
        var events = _world.Committed.Count;
        var calls = _world.Provisioner.Calls;
        var requests = _world.Requests.Count;

        var replay = await _world.SendAsync(OnboardingHarness.Command(key: "second-key", email: "other@example.test"));

        replay.Error.Code.Should().Be("onboarding.cnpj_taken");
        (_world.Committed.Count, _world.Provisioner.Calls, _world.Requests.Count).Should().Be((events, calls, requests));
    }

    [Fact]
    public async Task A_replay_of_a_Completed_request_returns_the_original_result_not_cnpj_taken()
    {
        var first = await _world.SendAsync();
        var calls = _world.Provisioner.Calls;

        var replay = await _world.SendAsync();

        replay.IsSuccess.Should().BeTrue("the CNPJ now belongs to the tenant of this very request");
        replay.Value.Should().Be(new OnboardTenantResult(first.Value.TenantId, Replayed: true));
        _world.Provisioner.Calls.Should().Be(calls);
        _world.Journal.Last().Should().Be("find-request", "the replay stops after the idempotency check");
    }

    [Fact]
    public async Task A_replay_with_the_fields_in_another_form_still_matches_the_stored_hash()
    {
        var first = await _world.SendAsync();

        var replay = await _world.SendAsync(OnboardingHarness.Command(
            legalName: $"  {OnboardingHarness.LegalName} ",
            cnpj: OnboardingHarness.CnpjDigits,
            email: $" {OnboardingHarness.Email.ToUpperInvariant()} ",
            first: $" {OnboardingHarness.FirstName}",
            last: $"{OnboardingHarness.LastName}  "));

        replay.Value.Should().Be(new OnboardTenantResult(first.Value.TenantId, Replayed: true));
    }

    [Theory]
    [InlineData("legalName")]
    [InlineData("cnpj")]
    [InlineData("email")]
    [InlineData("first")]
    [InlineData("last")]
    public async Task The_request_hash_covers_all_five_fields_so_changing_any_one_reuses_the_key(string field)
    {
        await _world.SendAsync();
        var changed = field switch
        {
            "legalName" => OnboardingHarness.Command(legalName: "Another Legal Name"),
            "cnpj" => OnboardingHarness.Command(cnpj: "00.000.000/0001-91"),
            "email" => OnboardingHarness.Command(email: "another@example.test"),
            "first" => OnboardingHarness.Command(first: "Anotherfirst"),
            _ => OnboardingHarness.Command(last: "Anotherlast"),
        };

        var result = await _world.SendAsync(changed);

        result.Error.Code.Should().Be(OnboardingIdempotency.KeyReusedCode);
        _world.Requests.Should().ContainSingle();
    }

    [Fact]
    public async Task A_pending_request_with_a_live_lease_answers_in_progress_without_calls()
    {
        _world.Provisioner.FailNext("create", Error.Unavailable("identity.unavailable", "down"));
        await _world.SendAsync();
        var calls = _world.Provisioner.Calls;

        var retry = await _world.SendAsync();

        retry.Error.Code.Should().Be(OnboardingIdempotency.InProgressCode);
        _world.Provisioner.Calls.Should().Be(calls);
    }

    [Fact]
    public async Task A_failure_after_step_one_leaves_the_tenant_Pending_with_no_compensation_and_no_completed_event()
    {
        _world.Provisioner.FailNext("assign", Error.Unavailable("identity.unavailable", "down"));

        var result = await _world.SendAsync();

        result.Error.Kind.Should().Be(ErrorKind.Unavailable);
        _world.Tenants.Should().ContainSingle().Which.Status.Should().Be(TenantStatus.Pending);
        _world.Requests.Should().ContainSingle().Which.Status.Should().Be(OnboardingRequestStatus.Pending);
        _world.Provisioner.Deletes.Should().Be(0);
        _world.Committed.OfType<TenantOnboardingCompleted>().Should().BeEmpty();
        _world.Committed.OfType<TenantOnboarded>().Should().BeEmpty();
    }

    [Fact]
    public async Task A_retry_after_the_lease_expires_resumes_at_the_first_unfinished_step_and_sends_one_invite()
    {
        _world.Provisioner.FailNext("invite", Error.Unavailable("identity.unavailable", "down"));
        await _world.SendAsync();
        _world.ExpireLeases();
        _world.Journal.Clear();

        var retry = await _world.SendAsync();

        retry.IsSuccess.Should().BeTrue();
        retry.Value.Replayed.Should().BeFalse();
        _world.Journal.Should().Equal("find-request", "take-lease", "kc:assign", "kc:invite", "commit", "commit");
        _world.Provisioner.UserCount.Should().Be(1);
        _world.Provisioner.Invites.Should().Be(1);
        _world.Tenants.Should().ContainSingle().Which.Status.Should().Be(TenantStatus.Active);
        _world.Committed.OfType<TenantOnboardingCompleted>().Should().ContainSingle();
    }

    [Fact]
    public async Task A_commit_failure_in_a_step_is_an_Unexpected_failure_that_leaves_the_request_resumable()
    {
        _world.NextCommitFailure = new InvalidOperationException("planted db failure with secret-ish text");

        var result = await _world.SendAsync();

        result.Error.Should().Match<Error>(e => e.Kind == ErrorKind.Unexpected && e.Code == OnboardingErrors.PersistenceFailedCode);
        result.Error.Message.Should().NotContain("planted");
        _world.Provisioner.Calls.Should().Be(0);
        _world.Tenants.Should().BeEmpty();
        _world.Committed.Should().BeEmpty();
    }

    [Fact]
    public async Task An_admin_email_taken_after_the_tenant_is_Pending_rejects_the_request_and_keeps_the_tenant_Pending()
    {
        _world.Provisioner.ForeignEmails.Add(OnboardingHarness.Email.ToLowerInvariant());

        var result = await _world.SendAsync();

        result.Error.Should().BeEquivalentTo(OnboardingErrors.AdminEmailTaken);
        var tenant = _world.Tenants.Should().ContainSingle().Subject;
        tenant.Status.Should().Be(TenantStatus.Pending, "it keeps its CNPJ until the abandon follow-up");
        var request = _world.Requests.Should().ContainSingle().Subject;
        request.Status.Should().Be(OnboardingRequestStatus.Rejected);
        request.LastErrorCode.Should().Be("onboarding.admin_email_taken");
        var completed = _world.Single<TenantOnboardingCompleted>();
        (completed.Outcome, completed.ErrorCode, completed.TenantId).Should().Be(("rejected", "onboarding.admin_email_taken", tenant.Id));
        _world.Committed.OfType<TenantOnboarded>().Should().BeEmpty();
        _world.Journal.Should().NotContain(["kc:assign", "kc:invite", "kc:delete"]);

        var replay = await _world.SendAsync();
        replay.Error.Code.Should().Be("onboarding.admin_email_taken");

        var sameCnpj = await _world.SendAsync(OnboardingHarness.Command(key: "another", email: "x@example.test"));
        sameCnpj.Error.Code.Should().Be("onboarding.cnpj_taken");
    }

    [Fact]
    public async Task A_race_loser_whose_insert_violates_ux_tenants_cnpj_is_recorded_as_cnpj_taken_in_a_new_transaction()
    {
        _world.NextCommitFailure = new UniqueConstraintViolationException(ITenantRepository.CnpjUniqueConstraintName);

        var result = await _world.SendAsync();

        result.Error.Code.Should().Be("onboarding.cnpj_taken");
        _world.Provisioner.Calls.Should().Be(0);
        _world.Journal.Should().Equal("find-request", "find-cnpj", "commit:failed", "commit");
        _world.Tenants.Should().BeEmpty();
        var request = _world.Requests.Should().ContainSingle().Subject;
        (request.Status, request.LastErrorCode).Should().Be((OnboardingRequestStatus.Rejected, "onboarding.cnpj_taken"));
        _world.Committed.Select(e => e.GetType()).Should().BeEquivalentTo(
            [typeof(TenantOnboardingRequested), typeof(TenantOnboardingCompleted)]);
        _world.Single<TenantOnboardingCompleted>().Outcome.Should().Be("rejected");
    }

    [Fact]
    public async Task Any_other_unique_violation_is_Unexpected_and_calls_no_provider()
    {
        _world.NextCommitFailure = new UniqueConstraintViolationException("ux_onboarding_requests_caller_key");

        var result = await _world.SendAsync();

        result.Error.Kind.Should().Be(ErrorKind.Unexpected);
        result.Error.Code.Should().NotBe("onboarding.cnpj_taken");
        _world.Provisioner.Calls.Should().Be(0);
        _world.Requests.Should().BeEmpty();
    }

    [Theory]
    [InlineData("key", "Acme", "11.222.333/0001-80", "a@b.test", "Ana", "Silva", "tenancy.cnpj_invalid")]
    [InlineData("key", "  ", "11.222.333/0001-81", "a@b.test", "Ana", "Silva", "tenancy.legal_name_invalid")]
    [InlineData("key", "Acme", "11.222.333/0001-81", "not-an-email", "Ana", "Silva", "onboarding.admin_email_invalid")]
    [InlineData("key", "Acme", "11.222.333/0001-81", "a@b.test", "", "Silva", "onboarding.admin_name_invalid")]
    [InlineData("key", "Acme", "11.222.333/0001-81", "a@b.test", "Ana", null, "onboarding.admin_name_invalid")]
    [InlineData("", "Acme", "11.222.333/0001-81", "a@b.test", "Ana", "Silva", "onboarding.idempotency_key_invalid")]
    public async Task An_invalid_field_is_a_Validation_error_before_any_store_or_provider_access(
        string key, string? legalName, string? cnpj, string? email, string? first, string? last, string code)
    {
        var result = await _world.SendAsync(OnboardingHarness.Command(key, legalName, cnpj, email, first, last));

        result.Error.Kind.Should().Be(ErrorKind.Validation);
        result.Error.Code.Should().Be(code);
        _world.Journal.Should().BeEmpty();
    }
    [Fact]
    public void The_tenancy_module_registers_the_three_onboarding_events_under_their_wire_names()
    {
        var services = new Microsoft.Extensions.DependencyInjection.ServiceCollection();
        services.AddIntegrationEventRegistry();
        services.AddTenancy();
        using var provider = services.BuildServiceProvider();
        var registry = provider.GetRequiredService<IntegrationEventRegistry>();
        var id = Guid.CreateVersion7();

        registry.Serialize(new TenantOnboarded(id, DateTimeOffset.UnixEpoch, id, "active")).Type
            .Should().Be("tenancy.tenant-onboarded.v1");
        registry.Serialize(new TenantOnboardingRequested(id, DateTimeOffset.UnixEpoch, id, id, "platform", "s", "c")).Type
            .Should().Be("tenancy.tenant-onboarding-requested.v1");
        registry.Serialize(new TenantOnboardingCompleted(id, DateTimeOffset.UnixEpoch, id, id, "platform", "s", "c", "succeeded", null)).Type
            .Should().Be("tenancy.tenant-onboarding-completed.v1");
    }
}
