using System.Diagnostics;
using Cotejo.Application.Abstractions.Messaging;
using Cotejo.Application.Abstractions.MultiTenancy;
using Cotejo.Application.Audit;
using Cotejo.Data.IntegrationTests.Infrastructure;
using Cotejo.Data.IntegrationTests.Messaging.Fixtures;
using Cotejo.Domain.Abstractions;
using Cotejo.Domain.Audit;
using Microsoft.Extensions.DependencyInjection;

namespace Cotejo.Data.IntegrationTests.Audit;

/// <summary>
/// Issue #134, ADR-0013 section 7 and ADR-0014 section 8: the outbox relay delivers the credential and onboarding events
/// to the Audit consumers, which write immutable <c>audit.audit_entries</c> rows on PostgreSQL.
/// </summary>
[Collection(PostgreSqlCollection.Name)]
public sealed class AuditConsumerTests(PostgreSqlFixture postgres) : IAsyncLifetime
{
    private MigratedDatabase _database = null!;

    public async Task InitializeAsync() => _database = await MigratedDatabase.CreateAsync(postgres.ConnectionString, "audit_consumers");

    public async Task DisposeAsync() => await _database.DisposeAsync();

    private async Task<IReadOnlyList<AuditOperationView>> OperationsAsync(RelayTestHost host, Guid? tenantId = null)
    {
        await using var scope = host.Services.CreateAsyncScope();
        return await scope.ServiceProvider.GetRequiredService<IAuditEntryRepository>()
            .ListOperationsAsync(tenantId, CancellationToken.None);
    }

    private Task<List<(Guid Id, string Phase, string Action, string? ClientId, string Actor, string? ActorClient, string? Outcome, string? ErrorCode, string? TraceId)>> RowsAsync() =>
        _database.QueryAsync(
            "SELECT id, phase, action, client_id, actor_subject, actor_client_id, outcome, error_code, trace_id FROM audit.audit_entries ORDER BY occurred_at",
            r => (r.GetGuid(0), r.GetString(1), r.GetString(2), r.IsDBNull(3) ? null : r.GetString(3), r.GetString(4),
                r.IsDBNull(5) ? null : r.GetString(5), r.IsDBNull(6) ? null : r.GetString(6), r.IsDBNull(7) ? null : r.GetString(7),
                r.IsDBNull(8) ? null : r.GetString(8)));

    [Fact]
    public async Task A_requested_and_completed_credential_pair_becomes_two_rows_and_one_operation_with_the_outcome()
    {
        using var host = AuditTestHost.Create(_database.ConnectionString);
        var tenant = EntityId.New();
        var operation = EntityId.New();
        var requested = AuditTestHost.CredentialRequested(tenant, operation, "rotate");
        var completed = AuditTestHost.CredentialCompleted(tenant, operation, action: "rotate");
        await host.EnqueueAsync([requested, completed]);

        (await host.DrainAsync()).Should().Be(2);

        var rows = await RowsAsync();
        rows.Select(r => (r.Id, r.Phase)).Should().Equal((requested.EventId, "requested"), (completed.EventId, "completed"));
        rows.Should().OnlyContain(r => r.Action == "rotate" && r.ClientId == AuditTestHost.ClientId && r.Actor == AuditTestHost.ActorSubject);
        var view = (await OperationsAsync(host)).Should().ContainSingle().Subject;
        view.OperationId.Should().Be(operation);
        view.TenantId.Should().Be(tenant);
        view.Outcome.Should().Be("succeeded");
        view.CompletedAt.Should().Be(completed.OccurredAt);
        view.RequestedAt.Should().Be(requested.OccurredAt);
        view.ActorSubject.Should().Be(AuditTestHost.ActorSubject);
    }

    [Fact]
    public async Task A_failed_completion_keeps_its_outcome_and_error_code()
    {
        using var host = AuditTestHost.Create(_database.ConnectionString);
        var tenant = EntityId.New();
        var operation = EntityId.New();
        await host.EnqueueAsync([
            AuditTestHost.CredentialRequested(tenant, operation),
            AuditTestHost.CredentialCompleted(tenant, operation, "failed", "credentials.unavailable")]);
        await host.DrainAsync();

        var view = (await OperationsAsync(host)).Should().ContainSingle().Subject;
        view.Outcome.Should().Be("failed");
        view.ErrorCode.Should().Be("credentials.unavailable");
    }

    [Fact]
    public async Task A_requested_event_with_no_completion_is_shown_with_outcome_unknown()
    {
        using var host = AuditTestHost.Create(_database.ConnectionString);
        var tenant = EntityId.New();
        var lonely = EntityId.New();
        var paired = EntityId.New();
        await host.EnqueueAsync([
            AuditTestHost.CredentialRequested(tenant, lonely, "revoke"),
            AuditTestHost.CredentialRequested(tenant, paired),
            AuditTestHost.CredentialCompleted(tenant, paired)]);
        await host.DrainAsync();

        var operations = await OperationsAsync(host);
        var unknown = operations.Should().ContainSingle(o => o.OperationId == lonely).Subject;
        unknown.Outcome.Should().Be("unknown").And.Be(AuditEntry.UnknownOutcome);
        unknown.CompletedAt.Should().BeNull();
        operations.Single(o => o.OperationId == paired).Outcome.Should().Be("succeeded");
    }

    [Fact]
    public async Task A_completion_delivered_before_its_request_still_pairs_with_it()
    {
        using var host = AuditTestHost.Create(_database.ConnectionString);
        var tenant = EntityId.New();
        var operation = EntityId.New();
        await host.EnqueueAsync([AuditTestHost.CredentialCompleted(tenant, operation)]);
        await host.DrainAsync();
        (await OperationsAsync(host)).Should().BeEmpty("a completion alone is not shown until its request arrives");

        await host.EnqueueAsync([AuditTestHost.CredentialRequested(tenant, operation)]);
        await host.DrainAsync();

        (await OperationsAsync(host)).Should().ContainSingle().Which.Outcome.Should().Be("succeeded");
    }

    [Fact]
    public async Task Delivering_the_same_event_again_writes_no_second_row()
    {
        using var host = AuditTestHost.Create(_database.ConnectionString);
        var requested = AuditTestHost.CredentialRequested(EntityId.New(), EntityId.New());
        await host.EnqueueAsync([requested]);
        await host.DrainAsync();

        var dispatcher = host.Services.GetRequiredService<IIntegrationEventDispatcher>();
        var results = await dispatcher.DispatchAsync(requested, CancellationToken.None);
        results.Should().ContainSingle().Which.IsSuccess.Should().BeTrue();
        await dispatcher.DispatchAsync(requested, CancellationToken.None);

        (await RowsAsync()).Should().ContainSingle();
        (await _database.QueryAsync(
                "SELECT consumer_name FROM messaging.processed_integration_events",
                r => r.GetString(0)))
            .Should().Equal(AuditConsumerNames.CredentialOperations).And.Equal("audit.credential-operations");
    }

    [Fact]
    public async Task The_trace_id_is_the_one_of_the_outbox_traceparent()
    {
        using var listener = new AuditTestHost.OutboxListener();
        using var host = AuditTestHost.Create(_database.ConnectionString);
        var tenant = EntityId.New();
        var requested = AuditTestHost.CredentialRequested(tenant, EntityId.New());
        string expectedTraceId;
        using (var producer = new Activity("test producer").SetIdFormat(ActivityIdFormat.W3C).Start())
        {
            expectedTraceId = producer.TraceId.ToHexString();
            await host.EnqueueAsync([requested]);
        }

        await host.DrainAsync();

        (await RowsAsync()).Should().ContainSingle().Which.TraceId.Should().Be(expectedTraceId);
        (await OperationsAsync(host)).Single().TraceId.Should().Be(expectedTraceId);
    }

    [Fact]
    public async Task Onboarding_events_are_stored_with_the_platform_actor_fields()
    {
        using var host = AuditTestHost.Create(_database.ConnectionString);
        var generatedTenant = EntityId.New();
        var operation = EntityId.New();
        await host.EnqueueAsync([
            AuditTestHost.OnboardingRequested(generatedTenant, operation),
            AuditTestHost.OnboardingCompleted(generatedTenant, operation, "rejected", "onboarding.cnpj_taken")]);
        await host.DrainAsync();

        var rows = await RowsAsync();
        rows.Should().HaveCount(2);
        rows.Should().OnlyContain(r => r.Action == "onboard" && r.ClientId == null
            && r.Actor == AuditTestHost.ActorSubject && r.ActorClient == AuditTestHost.PlatformClient);
        var principal = await _database.QueryAsync(
            "SELECT DISTINCT actor_principal_type, category, tenant_id FROM audit.audit_entries",
            r => (r.GetString(0), r.GetString(1), r.GetGuid(2)));
        principal.Should().ContainSingle().Which.Should().Be(("platform", "tenant-onboarding", generatedTenant));
        var view = (await OperationsAsync(host)).Should().ContainSingle().Subject;
        view.Outcome.Should().Be("rejected");
        view.ErrorCode.Should().Be("onboarding.cnpj_taken");
        view.ActorClientId.Should().Be(AuditTestHost.PlatformClient);
        (await _database.QueryAsync(
                "SELECT DISTINCT consumer_name FROM messaging.processed_integration_events", r => r.GetString(0)))
            .Should().Equal("audit.tenant-onboarding");
    }

    [Fact]
    public async Task The_trail_is_cross_tenant_whatever_tenant_the_reading_scope_is_bound_to()
    {
        using var host = AuditTestHost.Create(_database.ConnectionString);
        var tenantA = EntityId.New();
        var tenantB = EntityId.New();
        await host.EnqueueAsync([
            AuditTestHost.CredentialRequested(tenantA, EntityId.New()),
            AuditTestHost.CredentialRequested(tenantB, EntityId.New())]);
        await host.DrainAsync();

        await using var scope = host.Services.CreateAsyncScope();
        scope.ServiceProvider.GetRequiredService<ITenantContextSetter>().Set(tenantA);
        var repository = scope.ServiceProvider.GetRequiredService<IAuditEntryRepository>();

        (await repository.ListOperationsAsync(null, CancellationToken.None)).Select(o => o.TenantId)
            .Should().BeEquivalentTo([tenantA, tenantB], "the tenant query filter neither hides nor scopes the trail");
        (await repository.ListOperationsAsync(tenantB, CancellationToken.None)).Should().ContainSingle()
            .Which.TenantId.Should().Be(tenantB);
        scope.ServiceProvider.GetRequiredService<CotejoDbContext>().Model.FindEntityType(typeof(AuditEntry))!
            .GetDeclaredQueryFilters().Should().BeEmpty();
        typeof(AuditEntry).GetInterfaces().Should().NotContain(typeof(ITenantOwned));
    }
}
