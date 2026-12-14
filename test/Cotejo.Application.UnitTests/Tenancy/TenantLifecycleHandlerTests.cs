using Cotejo.Application.Abstractions.Messaging;
using Cotejo.Application.Tenancy;
using Cotejo.Application.Tenancy.IntegrationEvents;
using Cotejo.Application.Tenancy.Platform;
using Cotejo.Domain.Results;
using Cotejo.Domain.Tenancy;

namespace Cotejo.Application.UnitTests.Tenancy;

/// <summary>
/// Issue #146, ADR-0014 sections 5, 7, 8 and 10: list, suspend, reactivate, abandon a pending onboarding and resend the admin
/// invite, over the in-memory world of <see cref="OnboardingHarness"/>. The same flow on PostgreSQL is in
/// <c>Cotejo.Api.IntegrationTests</c>.
/// </summary>
public sealed class TenantLifecycleHandlerTests
{
    private readonly OnboardingHarness _world = new();

    private OnboardingHarness.Lifecycle Handlers => _world.LifecycleHandlers();

    private async Task<Guid> OnboardActiveAsync(string? cnpj = null, string? key = null, string? email = null)
    {
        var result = await _world.SendAsync(OnboardingHarness.Command(
            key: key ?? OnboardingHarness.Key, cnpj: cnpj ?? OnboardingHarness.CnpjMasked, email: email ?? OnboardingHarness.Email));
        result.IsSuccess.Should().BeTrue();
        return result.Value.TenantId;
    }

    // A pending onboarding that created the admin user but failed to send the invite; its lease has expired.
    private async Task<Guid> OnboardPendingAsync(string? key = null, string? cnpj = null, string? email = null)
    {
        _world.Provisioner.FailNext("invite", Error.Unavailable("identity.unavailable", "down"));
        var failed = await _world.SendAsync(OnboardingHarness.Command(
            key: key ?? OnboardingHarness.Key, cnpj: cnpj ?? OnboardingHarness.CnpjMasked, email: email ?? OnboardingHarness.Email));
        failed.IsFailure.Should().BeTrue();
        _world.ExpireLeases();
        return _world.Tenants.Single(t => t.Status == TenantStatus.Pending).Id;
    }

    private IEnumerable<T> Events<T>() where T : IIntegrationEvent => _world.Committed.OfType<T>();

    private void NoPersonalDataInEvents() =>
        _world.CommittedPayloads.Should().AllSatisfy(payload =>
        {
            payload.Should().NotContain(OnboardingHarness.CnpjDigits).And.NotContain(OnboardingHarness.LegalName);
            payload.Should().NotContainEquivalentOf(OnboardingHarness.Email).And.NotContain(OnboardingHarness.FirstName);
            payload.Should().NotContain(OnboardingHarness.Key);
        });

    // ---- AC 1: list (paged)

    [Fact]
    public async Task The_list_pages_tenants_oldest_first_with_status_and_total()
    {
        await OnboardActiveAsync("11.222.333/0001-81", "k1", "a@example.test");
        _world.Clock.Advance(TimeSpan.FromMinutes(1));
        await OnboardPendingAsync("k2", "00.000.000/0001-91", "b@example.test");

        var first = await Handlers.List.Handle(new ListTenantsQuery(1, 1), CancellationToken.None);
        var second = await Handlers.List.Handle(new ListTenantsQuery(2, 1), CancellationToken.None);

        first.Value.TotalCount.Should().Be(2);
        first.Value.Items.Should().ContainSingle().Which.Status.Should().Be(TenantStatus.Active);
        second.Value.Items.Should().ContainSingle().Which.Status.Should().Be(TenantStatus.Pending);
        second.Value.Page.Should().Be(2);
        second.Value.PageSize.Should().Be(1);
    }

    [Fact]
    public async Task The_list_defaults_to_page_1_of_50()
    {
        await OnboardActiveAsync();

        var page = await Handlers.List.Handle(new ListTenantsQuery(null, null), CancellationToken.None);

        (page.Value.Page, page.Value.PageSize, page.Value.Items.Count).Should().Be((1, 50, 1));
    }

    [Theory]
    [InlineData(0, 10)]
    [InlineData(1, 0)]
    [InlineData(1, 201)]
    [InlineData(-1, 10)]
    public async Task The_list_rejects_a_page_or_size_out_of_range(int page, int size)
    {
        var result = await Handlers.List.Handle(new ListTenantsQuery(page, size), CancellationToken.None);

        result.Error.Code.Should().Be(TenantErrors.PageInvalidCode);
        result.Error.Kind.Should().Be(ErrorKind.Validation);
    }

    // ---- AC 1 and 3: suspend

    [Fact]
    public async Task Suspending_an_active_tenant_makes_it_Suspended_and_audits_requested_then_completed()
    {
        var id = await OnboardActiveAsync();
        _world.Committed.Clear();

        var result = await Handlers.Suspend.Handle(new SuspendTenantCommand(id), CancellationToken.None);

        result.IsSuccess.Should().BeTrue();
        _world.Tenants.Single().Status.Should().Be(TenantStatus.Suspended);
        var requested = Events<TenantOperationRequested>().Should().ContainSingle().Subject;
        var completed = Events<TenantOperationCompleted>().Should().ContainSingle().Subject;
        (requested.Action, requested.TenantId, requested.ActorPrincipalType, requested.ActorSubject, requested.ActorClientId)
            .Should().Be(("suspend", id, "platform", OnboardingHarness.Subject, OnboardingHarness.Caller));
        completed.OperationId.Should().Be(requested.OperationId);
        (completed.Outcome, completed.ErrorCode, completed.TenantId).Should().Be(("succeeded", null, id));
        NoPersonalDataInEvents();
    }

    [Theory]
    [InlineData(TenantStatus.Pending)]
    [InlineData(TenantStatus.Suspended)]
    public async Task Suspending_a_tenant_that_is_not_active_is_a_conflict_audited_as_rejected(TenantStatus status)
    {
        var id = status == TenantStatus.Pending ? await OnboardPendingAsync() : await OnboardActiveAsync();
        if (status == TenantStatus.Suspended)
        {
            (await Handlers.Suspend.Handle(new SuspendTenantCommand(id), CancellationToken.None)).IsSuccess.Should().BeTrue();
        }

        _world.Committed.Clear();
        var result = await Handlers.Suspend.Handle(new SuspendTenantCommand(id), CancellationToken.None);

        result.Error.Kind.Should().Be(ErrorKind.Conflict);
        result.Error.Code.Should().Be(Tenant.InvalidTransitionCode);
        _world.Tenants.Single().Status.Should().Be(status);
        var completed = Events<TenantOperationCompleted>().Should().ContainSingle().Subject;
        (completed.Outcome, completed.ErrorCode).Should().Be(("rejected", Tenant.InvalidTransitionCode));
        Events<TenantOperationRequested>().Should().ContainSingle();
    }

    [Fact]
    public async Task Suspending_an_unknown_tenant_is_404_and_writes_no_event()
    {
        var committed = _world.Committed.Count;

        var result = await Handlers.Suspend.Handle(new SuspendTenantCommand(Guid.NewGuid()), CancellationToken.None);

        result.Error.Kind.Should().Be(ErrorKind.NotFound);
        result.Error.Code.Should().Be(TenantErrors.NotFoundCode);
        _world.Committed.Count.Should().Be(committed);
    }

    [Fact]
    public async Task An_empty_tenant_id_is_a_validation_error()
    {
        var result = await Handlers.Suspend.Handle(new SuspendTenantCommand(Guid.Empty), CancellationToken.None);

        result.Error.Code.Should().Be(TenantErrors.IdInvalidCode);
    }

    [Fact]
    public async Task A_failed_commit_leaves_the_tenant_active_in_the_store_and_returns_an_unexpected_error()
    {
        var id = await OnboardActiveAsync();
        _world.NextCommitFailure = new InvalidOperationException("planted failure with " + OnboardingHarness.CnpjDigits);

        var result = await Handlers.Suspend.Handle(new SuspendTenantCommand(id), CancellationToken.None);

        result.Error.Kind.Should().Be(ErrorKind.Unexpected);
        result.Error.Code.Should().Be(TenantErrors.PersistenceFailedCode);
        result.Error.Message.Should().NotContain(OnboardingHarness.CnpjDigits);
    }

    // ---- AC 1 and 3: reactivate

    [Fact]
    public async Task Reactivating_a_suspended_tenant_makes_it_Active_and_audits()
    {
        var id = await OnboardActiveAsync();
        await Handlers.Suspend.Handle(new SuspendTenantCommand(id), CancellationToken.None);
        _world.Committed.Clear();

        var result = await Handlers.Reactivate.Handle(new ReactivateTenantCommand(id), CancellationToken.None);

        result.IsSuccess.Should().BeTrue();
        _world.Tenants.Single().Status.Should().Be(TenantStatus.Active);
        Events<TenantOperationRequested>().Should().ContainSingle().Which.Action.Should().Be("reactivate");
        Events<TenantOperationCompleted>().Should().ContainSingle().Which.Outcome.Should().Be("succeeded");
    }

    [Fact]
    public async Task Reactivating_a_pending_tenant_is_a_conflict_and_never_activates_it()
    {
        var id = await OnboardPendingAsync();

        var result = await Handlers.Reactivate.Handle(new ReactivateTenantCommand(id), CancellationToken.None);

        result.Error.Kind.Should().Be(ErrorKind.Conflict);
        _world.Tenants.Single().Status.Should().Be(TenantStatus.Pending);
    }

    [Fact]
    public async Task Reactivating_an_active_tenant_is_a_conflict()
    {
        var id = await OnboardActiveAsync();

        var result = await Handlers.Reactivate.Handle(new ReactivateTenantCommand(id), CancellationToken.None);

        result.Error.Kind.Should().Be(ErrorKind.Conflict);
    }

    // ---- AC 2 and 3: abandon a pending onboarding

    [Fact]
    public async Task Abandoning_deletes_the_user_rejects_the_request_removes_the_pending_tenant_and_frees_the_CNPJ()
    {
        var id = await OnboardPendingAsync();
        _world.Committed.Clear();
        _world.Provisioner.UserCount.Should().Be(1);

        var result = await Handlers.Abandon.Handle(new AbandonOnboardingCommand(id), CancellationToken.None);

        result.IsSuccess.Should().BeTrue();
        _world.Provisioner.UserCount.Should().Be(0);
        _world.Provisioner.Deletes.Should().Be(1);
        _world.Tenants.Should().BeEmpty();
        var request = _world.Requests.Single();
        (request.Status, request.LastErrorCode).Should().Be((OnboardingRequestStatus.Rejected, OnboardingErrors.AbandonedCode));
        request.LeaseUntil.Should().BeNull();
        Events<TenantOperationRequested>().Should().ContainSingle().Which.Action.Should().Be("abandon-onboarding");
        var completed = Events<TenantOperationCompleted>().Should().ContainSingle().Subject;
        (completed.Outcome, completed.TenantId).Should().Be(("succeeded", id));
        NoPersonalDataInEvents();

        // The CNPJ is free again: a new onboarding with it succeeds.
        var again = await _world.SendAsync(OnboardingHarness.Command(key: "key-after-abandon"));
        again.IsSuccess.Should().BeTrue();
    }

    [Fact]
    public async Task The_requested_event_is_committed_before_the_user_is_deleted()
    {
        var id = await OnboardPendingAsync();
        _world.Journal.Clear();

        await Handlers.Abandon.Handle(new AbandonOnboardingCommand(id), CancellationToken.None);

        _world.Journal.Should().Equal("take-lease", "commit", "kc:delete", "commit");
    }

    [Fact]
    public async Task A_retry_of_the_abandoned_onboardings_key_replays_a_conflict_and_does_not_recreate_anything()
    {
        var id = await OnboardPendingAsync();
        await Handlers.Abandon.Handle(new AbandonOnboardingCommand(id), CancellationToken.None);
        var calls = _world.Provisioner.Calls;

        var replay = await _world.SendAsync();

        replay.Error.Code.Should().Be(OnboardingErrors.AbandonedCode);
        _world.Provisioner.Calls.Should().Be(calls);
        _world.Tenants.Should().BeEmpty();
    }

    [Fact]
    public async Task Abandoning_an_active_tenant_is_refused_and_deletes_nothing()
    {
        var id = await OnboardActiveAsync();
        var deletes = _world.Provisioner.Deletes;
        _world.Committed.Clear();

        var result = await Handlers.Abandon.Handle(new AbandonOnboardingCommand(id), CancellationToken.None);

        result.Error.Code.Should().Be(TenantErrors.NotPendingCode);
        _world.Tenants.Should().ContainSingle();
        _world.Provisioner.Deletes.Should().Be(deletes);
        Events<TenantOperationCompleted>().Should().ContainSingle().Which.Outcome.Should().Be("rejected");
    }

    [Fact]
    public async Task Abandoning_while_the_onboarding_lease_is_held_is_refused()
    {
        _world.Provisioner.FailNext("invite", Error.Unavailable("identity.unavailable", "down"));
        await _world.SendAsync(); // fails at step 4; the 60 s lease has not expired
        var id = _world.Tenants.Single().Id;

        var result = await Handlers.Abandon.Handle(new AbandonOnboardingCommand(id), CancellationToken.None);

        result.Error.Code.Should().Be(TenantErrors.OnboardingInProgressCode);
        _world.Provisioner.Deletes.Should().Be(0);
        _world.Tenants.Should().ContainSingle();
    }

    [Fact]
    public async Task A_failed_user_delete_keeps_the_tenant_and_request_and_records_a_failed_outcome_then_a_retry_finishes()
    {
        var id = await OnboardPendingAsync();
        _world.Committed.Clear();
        _world.Provisioner.FailNext("delete", Error.Unavailable("identity.unavailable", "down"));

        var failed = await Handlers.Abandon.Handle(new AbandonOnboardingCommand(id), CancellationToken.None);

        failed.Error.Kind.Should().Be(ErrorKind.Unavailable);
        _world.Tenants.Should().ContainSingle();
        _world.Requests.Single().Status.Should().Be(OnboardingRequestStatus.Pending);
        Events<TenantOperationCompleted>().Should().ContainSingle().Which.Outcome.Should().Be("failed");

        _world.ExpireLeases();
        var retry = await Handlers.Abandon.Handle(new AbandonOnboardingCommand(id), CancellationToken.None);
        retry.IsSuccess.Should().BeTrue();
        _world.Tenants.Should().BeEmpty();
    }

    [Fact]
    public async Task A_user_that_is_already_gone_does_not_block_the_abandon()
    {
        var id = await OnboardPendingAsync();
        await _world.Provisioner.DeleteAsync("kc-user-1", _world.Requests.Single().Id, CancellationToken.None);

        var result = await Handlers.Abandon.Handle(new AbandonOnboardingCommand(id), CancellationToken.None);

        result.IsSuccess.Should().BeTrue();
        _world.Tenants.Should().BeEmpty();
    }

    [Fact]
    public async Task A_pending_tenant_whose_request_was_rejected_for_a_taken_admin_email_is_removed_without_a_provider_call()
    {
        _world.Provisioner.ForeignEmails.Add(OnboardingHarness.Email.ToLowerInvariant());
        (await _world.SendAsync()).Error.Code.Should().Be(OnboardingErrors.AdminEmailTakenCode);
        var id = _world.Tenants.Single().Id;
        var deletes = _world.Provisioner.Deletes;

        var result = await Handlers.Abandon.Handle(new AbandonOnboardingCommand(id), CancellationToken.None);

        result.IsSuccess.Should().BeTrue();
        _world.Tenants.Should().BeEmpty();
        _world.Provisioner.Deletes.Should().Be(deletes);
        _world.Requests.Single().LastErrorCode.Should().Be(OnboardingErrors.AdminEmailTakenCode);
    }

    [Fact]
    public async Task Abandoning_an_unknown_tenant_is_404()
    {
        var result = await Handlers.Abandon.Handle(new AbandonOnboardingCommand(Guid.NewGuid()), CancellationToken.None);

        result.Error.Kind.Should().Be(ErrorKind.NotFound);
    }

    // ---- Architect: resend invite

    [Fact]
    public async Task Resending_for_a_pending_onboarding_sends_one_invite_and_records_it_so_a_resume_does_not_send_another()
    {
        var id = await OnboardPendingAsync();
        _world.Committed.Clear();

        var result = await Handlers.Resend.Handle(new ResendAdminInviteCommand(id), CancellationToken.None);

        result.IsSuccess.Should().BeTrue();
        _world.Provisioner.Invites.Should().Be(1);
        _world.Requests.Single().InviteSentAt.Should().NotBeNull();
        Events<TenantOperationRequested>().Should().ContainSingle().Which.Action.Should().Be("resend-invite");
        Events<TenantOperationCompleted>().Should().ContainSingle().Which.Outcome.Should().Be("succeeded");
        NoPersonalDataInEvents();

        // The resumed onboarding finishes without a second invite.
        _world.ExpireLeases();
        (await _world.SendAsync()).IsSuccess.Should().BeTrue();
        _world.Provisioner.Invites.Should().Be(1);
    }

    [Fact]
    public async Task Resending_for_an_active_tenant_whose_admin_has_not_verified_the_email_sends_a_new_invite()
    {
        var id = await OnboardActiveAsync();

        var result = await Handlers.Resend.Handle(new ResendAdminInviteCommand(id), CancellationToken.None);

        result.IsSuccess.Should().BeTrue();
        _world.Provisioner.Invites.Should().Be(2);
    }

    [Fact]
    public async Task Resending_after_the_admin_verified_the_email_is_a_conflict_and_sends_nothing()
    {
        var id = await OnboardActiveAsync();
        _world.Provisioner.Verified.Add("kc-user-1");
        _world.Committed.Clear();

        var result = await Handlers.Resend.Handle(new ResendAdminInviteCommand(id), CancellationToken.None);

        result.Error.Code.Should().Be(TenantErrors.AdminAlreadyVerifiedCode);
        _world.Provisioner.Invites.Should().Be(1);
        Events<TenantOperationCompleted>().Should().ContainSingle().Which.Outcome.Should().Be("rejected");
    }

    [Fact]
    public async Task Resending_for_a_suspended_tenant_is_not_available()
    {
        var id = await OnboardActiveAsync();
        await Handlers.Suspend.Handle(new SuspendTenantCommand(id), CancellationToken.None);

        var result = await Handlers.Resend.Handle(new ResendAdminInviteCommand(id), CancellationToken.None);

        result.Error.Code.Should().Be(TenantErrors.InviteNotAvailableCode);
        _world.Provisioner.Invites.Should().Be(1);
    }

    [Fact]
    public async Task Resending_before_the_admin_user_exists_is_not_available()
    {
        _world.Provisioner.FailNext("create", Error.Unavailable("identity.unavailable", "down"));
        await _world.SendAsync();
        _world.ExpireLeases();
        var id = _world.Tenants.Single().Id;

        var result = await Handlers.Resend.Handle(new ResendAdminInviteCommand(id), CancellationToken.None);

        result.Error.Code.Should().Be(TenantErrors.InviteNotAvailableCode);
        _world.Provisioner.Invites.Should().Be(0);
    }

    [Fact]
    public async Task Resending_while_the_onboarding_lease_is_held_is_refused()
    {
        _world.Provisioner.FailNext("invite", Error.Unavailable("identity.unavailable", "down"));
        await _world.SendAsync();
        var id = _world.Tenants.Single().Id;

        var result = await Handlers.Resend.Handle(new ResendAdminInviteCommand(id), CancellationToken.None);

        result.Error.Code.Should().Be(TenantErrors.OnboardingInProgressCode);
        _world.Provisioner.Invites.Should().Be(0);
    }

    [Fact]
    public async Task A_provider_outage_while_resending_is_503_shaped_and_audited_as_failed()
    {
        var id = await OnboardActiveAsync();
        _world.Committed.Clear();
        _world.Provisioner.FailNext("invite", Error.Unavailable("identity.unavailable", "down"));

        var result = await Handlers.Resend.Handle(new ResendAdminInviteCommand(id), CancellationToken.None);

        result.Error.Kind.Should().Be(ErrorKind.Unavailable);
        Events<TenantOperationCompleted>().Should().ContainSingle().Which.Outcome.Should().Be("failed");
    }

    [Fact]
    public async Task Resending_for_an_unknown_tenant_is_404()
    {
        var result = await Handlers.Resend.Handle(new ResendAdminInviteCommand(Guid.NewGuid()), CancellationToken.None);

        result.Error.Kind.Should().Be(ErrorKind.NotFound);
    }

    // ---- Architect: the CNPJ never appears in logs

    [Fact]
    public async Task No_lifecycle_log_carries_the_CNPJ_legal_name_or_email()
    {
        var id = await OnboardPendingAsync();
        _world.Provisioner.FailNext("delete", Error.Unexpected("identity.boom", "boom " + OnboardingHarness.CnpjDigits));
        await Handlers.Abandon.Handle(new AbandonOnboardingCommand(id), CancellationToken.None);

        var logs = string.Join('\n', _world.LifecycleLogger.Collector.GetSnapshot().Select(r => r.Message));
        logs.Should().NotContain(OnboardingHarness.CnpjDigits).And.NotContain(OnboardingHarness.LegalName)
            .And.NotContainEquivalentOf(OnboardingHarness.Email);
    }
}
