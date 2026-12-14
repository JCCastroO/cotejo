using Cotejo.Application.Abstractions.MultiTenancy;
using Cotejo.Application.Tenancy.Platform;
using Cotejo.Data.IntegrationTests.Infrastructure;
using Cotejo.Domain.Results;

namespace Cotejo.Data.IntegrationTests.Tenancy;

/// <summary>
/// Issue #144, ADR-0014 section 5: the OnboardTenant steps on PostgreSQL with the production wiring. A failure at each step
/// followed by a retry with the same key ends with one Tenant, one user, one invite and one completed event; a failed
/// onboarding is never compensated; and two concurrent calls with the same CNPJ end with one success and one
/// <c>cnpj_taken</c>.
/// </summary>
[Collection(PostgreSqlCollection.Name)]
public sealed class OnboardTenantStepsTests(PostgreSqlFixture postgres) : IAsyncLifetime
{
    private static readonly Error Down = Error.Unavailable("identity.unavailable", "The identity provider is unavailable.");

    private OnboardingTestHost _host = null!;

    public async Task InitializeAsync() => _host = await OnboardingTestHost.CreateAsync(postgres.ConnectionString);

    public async Task DisposeAsync() => await _host.DisposeAsync();

    [Fact]
    public async Task A_successful_run_writes_one_active_tenant_one_completed_request_and_the_three_events()
    {
        var result = await _host.SendAsync();

        result.IsSuccess.Should().BeTrue();
        await AssertExactlyOnceAsync();
        (await _host.OutboxCountAsync("tenancy.tenant-onboarding-requested.v1")).Should().Be(1);
        (await _host.ScalarAsync<string>("select status from tenancy.onboarding_requests")).Should().Be("Completed");
        (await _host.CountAsync("select count(*) from tenancy.onboarding_requests where invite_sent_at is not null and keycloak_user_id is not null"))
            .Should().Be(1);
        (await _host.CountAsync(
            $"select count(*) from messaging.outbox_messages where tenant_id = '{result.Value.TenantId}'")).Should().Be(3,
            "the events carry the new tenant's id although the request had no tenant context");
    }

    public static TheoryData<string> FaultScenarios => new()
    {
        "step 1: transaction 1 fails",
        "step 2: the user cannot be created",
        "step 2: the user is created but the answer is lost",
        "step 2: the user id cannot be stored",
        "step 3: the role cannot be assigned",
        "step 4: the invite cannot be sent",
        "step 5: transaction 2 fails",
        "step 5: transaction 2 commits but the call reports a failure",
    };

    [Theory]
    [MemberData(nameof(FaultScenarios))]
    public async Task A_failure_at_each_step_then_a_retry_with_the_same_key_ends_with_exactly_one_of_everything(string scenario)
    {
        _host.Faults.Reset();
        switch (scenario[..7])
        {
            case "step 1:":
                _host.Faults.FailCommit = 1;
                break;
            case "step 2:" when scenario.Contains("cannot be created", StringComparison.Ordinal):
                _host.Provisioner.FailNext("create", Down);
                break;
            case "step 2:" when scenario.Contains("answer is lost", StringComparison.Ordinal):
                _host.Provisioner.FailNext("create-lost", Down);
                break;
            case "step 2:":
                _host.Faults.FailCommit = 2;
                break;
            case "step 3:":
                _host.Provisioner.FailNext("assign", Down);
                break;
            case "step 4:":
                _host.Provisioner.FailNext("invite", Down);
                break;
            default:
                _host.Faults.FailCommit = 4;
                _host.Faults.FailAfterCommit = scenario.Contains("commits but", StringComparison.Ordinal);
                break;
        }

        var failed = await _host.SendAsync();

        failed.IsFailure.Should().BeTrue(scenario);
        failed.Error.Message.Should().NotContain("planted");
        var tenantsBeforeRetry = await _host.CountAsync("select count(*) from tenancy.tenants");
        var completedBeforeRetry = await _host.OutboxCountAsync("tenancy.tenant-onboarding-completed.v1");
        if (!scenario.Contains("commits but", StringComparison.Ordinal))
        {
            completedBeforeRetry.Should().Be(0, "a failed onboarding records no completion");
            (await _host.CountAsync("select count(*) from tenancy.tenants where status = 'Active'")).Should().Be(0);
        }

        if (!scenario.StartsWith("step 1", StringComparison.Ordinal) && !scenario.Contains("commits but", StringComparison.Ordinal))
        {
            tenantsBeforeRetry.Should().Be(1, "the pending tenant stays");
            (await _host.ScalarAsync<string>("select status from tenancy.onboarding_requests")).Should().Be("Pending");
        }

        _host.ExpireLeases();
        _host.Faults.Reset();
        var retried = await _host.SendAsync();

        retried.IsSuccess.Should().BeTrue(scenario);
        await AssertExactlyOnceAsync();
    }

    [Fact]
    public async Task A_retry_before_the_lease_expires_answers_in_progress_and_touches_nothing()
    {
        _host.Provisioner.FailNext("assign", Down);
        await _host.SendAsync();
        var calls = _host.Provisioner.Calls;

        var retry = await _host.SendAsync();

        retry.Error.Code.Should().Be("onboarding.in_progress");
        _host.Provisioner.Calls.Should().Be(calls);
    }

    [Fact]
    public async Task A_failed_onboarding_is_never_compensated_and_stays_Pending()
    {
        _host.Provisioner.FailNext("invite", Down);

        await _host.SendAsync();
        _host.ExpireLeases();

        _host.Provisioner.Deletes.Should().Be(0);
        _host.Provisioner.UserCount.Should().Be(1, "the user the earlier steps created is kept for the resume");
        (await _host.CountAsync("select count(*) from tenancy.tenants where status = 'Pending'")).Should().Be(1);
        (await _host.ScalarAsync<string>("select status from tenancy.onboarding_requests")).Should().Be("Pending");
        (await _host.CountAsync("select count(*) from tenancy.onboarding_requests where invite_sent_at is null and keycloak_user_id is not null"))
            .Should().Be(1);
        (await _host.OutboxCountAsync("tenancy.tenant-onboarding-completed.v1")).Should().Be(0);
        (await _host.OutboxCountAsync("tenancy.tenant-onboarded.v1")).Should().Be(0);
    }

    [Fact]
    public async Task A_taken_CNPJ_is_rejected_recorded_and_replayed_without_any_Admin_API_call()
    {
        var first = await _host.SendAsync();
        var calls = _host.Provisioner.Calls;

        var second = await _host.SendAsync(OnboardingTestHost.Command(key: "second-key", email: "other@example.test"));
        var replay = await _host.SendAsync(OnboardingTestHost.Command(key: "second-key", email: "other@example.test"));

        second.Error.Code.Should().Be("onboarding.cnpj_taken");
        replay.Error.Code.Should().Be("onboarding.cnpj_taken");
        _host.Provisioner.Calls.Should().Be(calls, "a taken CNPJ never triggers an Admin API call");
        (await _host.CountAsync("select count(*) from tenancy.tenants")).Should().Be(1);
        (await _host.CountAsync(
            "select count(*) from tenancy.onboarding_requests where status = 'Rejected' and last_error_code = 'onboarding.cnpj_taken'"))
            .Should().Be(1);
        (await _host.OutboxCountAsync("tenancy.tenant-onboarding-requested.v1")).Should().Be(2);
        (await _host.OutboxCountAsync("tenancy.tenant-onboarding-completed.v1")).Should().Be(2);
        (await _host.CountAsync(
            "select count(*) from messaging.outbox_messages where type = 'tenancy.tenant-onboarding-completed.v1' and payload->>'outcome' = 'rejected'"))
            .Should().Be(1, "the replay writes no new event");

        var replayOfFirst = await _host.SendAsync();
        replayOfFirst.Value.Should().Be(new OnboardTenantResult(first.Value.TenantId, Replayed: true));
    }

    [Fact]
    public async Task Two_concurrent_requests_with_the_same_CNPJ_end_with_one_success_and_one_cnpj_taken()
    {
        _host.Faults.GateFirstCommits(2);

        var results = await Task.WhenAll(
            _host.SendAsync(OnboardingTestHost.Command(key: "key-a", email: "a@example.test")),
            _host.SendAsync(OnboardingTestHost.Command(key: "key-b", email: "b@example.test")));

        results.Count(r => r.IsSuccess).Should().Be(1);
        var loser = results.Single(r => r.IsFailure);
        loser.Error.Code.Should().Be("onboarding.cnpj_taken", "the 23505 of ux_tenants_cnpj is rolled back and recorded, not Unexpected");
        _host.Provisioner.UserCount.Should().Be(1);
        _host.Provisioner.Calls.Should().Be(3, "only the winner called the identity provider: create, assign, invite");
        (await _host.CountAsync("select count(*) from tenancy.tenants where status = 'Active'")).Should().Be(1);
        (await _host.CountAsync("select count(*) from tenancy.tenants")).Should().Be(1);
        (await _host.CountAsync("select count(*) from tenancy.onboarding_requests where status = 'Completed'")).Should().Be(1);
        (await _host.CountAsync(
            "select count(*) from tenancy.onboarding_requests where status = 'Rejected' and last_error_code = 'onboarding.cnpj_taken'"))
            .Should().Be(1);
        (await _host.OutboxCountAsync("tenancy.tenant-onboarding-requested.v1")).Should().Be(2);
        (await _host.OutboxCountAsync("tenancy.tenant-onboarding-completed.v1")).Should().Be(2);
        (await _host.OutboxCountAsync("tenancy.tenant-onboarded.v1")).Should().Be(1);
        (await _host.CountAsync(
            "select count(*) from tenancy.onboarding_requests r where status = 'Rejected' and not exists (select 1 from tenancy.tenants t where t.id = r.tenant_id)"))
            .Should().Be(1, "the loser's generated id never became a tenant");
    }

    [Fact]
    public async Task A_unique_violation_on_another_index_is_Unexpected_not_cnpj_taken()
    {
        _host.Faults.GateFirstCommits(2);

        // The same key, two different CNPJs: only ux_onboarding_requests_caller_key can be violated.
        var results = await Task.WhenAll(
            _host.SendAsync(OnboardingTestHost.Command(key: "same-key", cnpj: OnboardingTestHost.CnpjMasked, email: "a@example.test")),
            _host.SendAsync(OnboardingTestHost.Command(key: "same-key", cnpj: OnboardingTestHost.OtherCnpjMasked, email: "a@example.test")));

        results.Count(r => r.IsSuccess).Should().Be(1);
        var loser = results.Single(r => r.IsFailure);
        loser.Error.Kind.Should().Be(ErrorKind.Unexpected);
        loser.Error.Code.Should().NotBe("onboarding.cnpj_taken");
        (await _host.CountAsync("select count(*) from tenancy.onboarding_requests where status = 'Rejected'")).Should().Be(0);
        (await _host.CountAsync("select count(*) from tenancy.tenants")).Should().Be(1);
    }

    [Fact]
    public async Task An_admin_email_taken_after_the_tenant_is_Pending_leaves_it_Pending_holding_its_CNPJ()
    {
        _host.Provisioner.FailNext("create", Error.Conflict("onboarding.admin_email_taken", "taken"));

        var result = await _host.SendAsync();
        var other = await _host.SendAsync(OnboardingTestHost.Command(key: "another-key", email: "x@example.test"));

        result.Error.Code.Should().Be("onboarding.admin_email_taken");
        other.Error.Code.Should().Be("onboarding.cnpj_taken", "the pending tenant holds its CNPJ");
        (await _host.CountAsync("select count(*) from tenancy.tenants where status = 'Pending'")).Should().Be(1);
        (await _host.CountAsync(
            "select count(*) from tenancy.onboarding_requests where status = 'Rejected' and last_error_code = 'onboarding.admin_email_taken'"))
            .Should().Be(1);
        (await _host.OutboxCountAsync("tenancy.tenant-onboarded.v1")).Should().Be(0);
    }

    [Fact]
    public async Task Persisted_events_carry_the_actor_and_tenant_ids_and_no_personal_data_or_key()
    {
        await _host.SendAsync();
        await _host.SendAsync(OnboardingTestHost.Command(key: "second-key", email: "other@example.test"));

        var payloads = await _host.OutboxPayloadsAsync();

        payloads.Should().HaveCount(5);
        foreach (var payload in payloads)
        {
            payload.Should().NotContainAny(
                OnboardingTestHost.CnpjDigits,
                OnboardingTestHost.CnpjMasked,
                OnboardingTestHost.LegalName,
                OnboardingTestHost.Email,
                OnboardingTestHost.Email.ToLowerInvariant(),
                OnboardingTestHost.FirstName,
                OnboardingTestHost.LastName,
                OnboardingTestHost.Key,
                "second-key",
                "other@example.test");
        }

        var withActor = payloads.Where(p => p.Contains("actorClientId", StringComparison.Ordinal)).ToList();
        withActor.Should().HaveCount(4, "a requested and a completed event for each of the two requests");
        foreach (var payload in withActor)
        {
            payload.Should().Contain("\"actorPrincipalType\": \"platform\"")
                .And.Contain(OnboardingTestHost.Subject)
                .And.Contain(OnboardingTestHost.Caller);
        }
    }

    [Theory]
    [InlineData(ActorKind.User)]
    [InlineData(ActorKind.Service)]
    public async Task The_outbox_writer_refuses_the_onboarding_events_of_a_non_platform_actor_without_a_tenant_context(ActorKind actor)
    {
        var act = () => _host.SendAsync(actor: actor);

        await act.Should().ThrowAsync<InvalidOperationException>();
        (await _host.CountAsync("select count(*) from tenancy.tenants")).Should().Be(0);
        (await _host.CountAsync("select count(*) from messaging.outbox_messages")).Should().Be(0);
        _host.Provisioner.Calls.Should().Be(0);
    }

    private async Task AssertExactlyOnceAsync()
    {
        (await _host.CountAsync("select count(*) from tenancy.tenants")).Should().Be(1, "one Tenant");
        (await _host.CountAsync("select count(*) from tenancy.tenants where status = 'Active'")).Should().Be(1);
        _host.Provisioner.UserCount.Should().Be(1, "one user");
        _host.Provisioner.Creates.Should().Be(1);
        _host.Provisioner.Invites.Should().Be(1, "one invite");
        (await _host.OutboxCountAsync("tenancy.tenant-onboarding-completed.v1")).Should().Be(1, "one completed event");
        (await _host.OutboxCountAsync("tenancy.tenant-onboarded.v1")).Should().Be(1);
        (await _host.OutboxCountAsync("tenancy.tenant-onboarding-requested.v1")).Should().Be(1);
        (await _host.CountAsync("select count(*) from tenancy.onboarding_requests where status = 'Completed'")).Should().Be(1);
    }
}
