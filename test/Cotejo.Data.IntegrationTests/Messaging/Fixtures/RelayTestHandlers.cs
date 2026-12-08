using System.Collections.Concurrent;
using Cotejo.Application.Abstractions.Messaging;
using Cotejo.Application.Ledger.IntegrationEvents;
using Cotejo.Domain.Results;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;

namespace Cotejo.Data.IntegrationTests.Messaging.Fixtures;

/// <summary>Singleton journal of deliveries: every event received, by consumer, in order.</summary>
public sealed class DeliveryJournal
{
    private readonly ConcurrentQueue<(string Consumer, IIntegrationEvent Event)> _deliveries = new();

    public IReadOnlyList<(string Consumer, IIntegrationEvent Event)> Deliveries => [.. _deliveries];

    public void Record(string consumer, IIntegrationEvent evt) => _deliveries.Enqueue((consumer, evt));

    public IReadOnlyList<IIntegrationEvent> EventsOf(string consumer) =>
        [.. Deliveries.Where(delivery => delivery.Consumer == consumer).Select(delivery => delivery.Event)];
}

/// <summary>Records every delivery and succeeds.</summary>
public sealed class CountingChargeHandler(DeliveryJournal journal) : IIntegrationEventHandler<RelayTestChargeRecorded>
{
    public const string Name = "reconciliation.relay-test-count-charge";

    public string ConsumerName => Name;

    public ValueTask<Result> HandleAsync(RelayTestChargeRecorded integrationEvent, CancellationToken cancellationToken)
    {
        journal.Record(Name, integrationEvent);
        return ValueTask.FromResult(Result.Success());
    }
}

/// <summary>Singleton switch: while <see cref="Fail"/> is set, <see cref="SwitchableChargeHandler"/> fails.</summary>
public sealed class FailureSwitch
{
    public const string ErrorCode = "RelayTest.Failed";

    public volatile bool Fail;
}

/// <summary>Records every delivery, then fails or succeeds as the <see cref="FailureSwitch"/> says.</summary>
public sealed class SwitchableChargeHandler(DeliveryJournal journal, FailureSwitch failureSwitch)
    : IIntegrationEventHandler<RelayTestChargeRecorded>
{
    public const string Name = "closing.relay-test-switchable-charge";

    public string ConsumerName => Name;

    public ValueTask<Result> HandleAsync(RelayTestChargeRecorded integrationEvent, CancellationToken cancellationToken)
    {
        journal.Record(Name, integrationEvent);
        return ValueTask.FromResult(failureSwitch.Fail
            ? Result.Failure(Error.Unexpected(FailureSwitch.ErrorCode, "switched to fail"))
            : Result.Success());
    }
}

/// <summary>What <see cref="DbContextProbeHandler"/> saw on its own scoped <see cref="CotejoDbContext"/>.</summary>
public sealed record DbContextProbe(
    string Consumer,
    DbContextId DbContextId,
    int BackendPid,
    bool InTransaction,
    int LockableOutboxRows,
    long HandlerTransactionId,
    long ClaimTransactionId);

/// <summary>Singleton journal of <see cref="DbContextProbe"/>s.</summary>
public sealed class DbContextProbeJournal
{
    private readonly ConcurrentQueue<DbContextProbe> _probes = new();

    public IReadOnlyList<DbContextProbe> Probes => [.. _probes];

    public void Record(DbContextProbe probe) => _probes.Enqueue(probe);
}

/// <summary>
/// Probes the <see cref="CotejoDbContext"/> of its scope while the relay holds the claim: the backend
/// pid of its connection, whether the context is enlisted in a transaction, and how many rows of the
/// claimed message it could lock with <c>FOR UPDATE SKIP LOCKED</c>. On the claim connection the row
/// would be lockable (a session never skips its own locks); on another connection it is skipped.
/// Then writes a row of <c>relay_tests.probe_writes</c> through the same context and commits it.
/// </summary>
public abstract class DbContextProbeHandler(CotejoDbContext dbContext, DbContextProbeJournal journal)
    : IIntegrationEventHandler<RelayTestChargeRecorded>
{
    public const string CreateTableSql =
        "CREATE SCHEMA relay_tests; CREATE TABLE relay_tests.probe_writes (event_id uuid NOT NULL, consumer text NOT NULL);";

    public abstract string ConsumerName { get; }

    public async ValueTask<Result> HandleAsync(RelayTestChargeRecorded integrationEvent, CancellationToken cancellationToken)
    {
        var pid = (await dbContext.Database
            .SqlQuery<int>($"SELECT pg_backend_pid() AS \"Value\"")
            .ToListAsync(cancellationToken)).Single();
        var inTransaction = dbContext.Database.CurrentTransaction is not null;
        var lockable = (await dbContext.Database
            .SqlQuery<Guid>($"SELECT id AS \"Value\" FROM messaging.outbox_messages WHERE id = {integrationEvent.EventId} FOR UPDATE SKIP LOCKED")
            .ToListAsync(cancellationToken)).Count;

        var handlerXid = (await dbContext.Database
            .SqlQuery<long>($"SELECT txid_current() AS \"Value\"")
            .ToListAsync(cancellationToken)).Single();
        // A row locked FOR UPDATE carries the locking (claim) transaction's id in xmax.
        var claimXid = (await dbContext.Database
            .SqlQuery<long>($"SELECT xmax::text::bigint AS \"Value\" FROM messaging.outbox_messages WHERE id = {integrationEvent.EventId}")
            .ToListAsync(cancellationToken)).Single();

        journal.Record(new DbContextProbe(ConsumerName, dbContext.ContextId, pid, inTransaction, lockable, handlerXid, claimXid));

        await dbContext.Database.ExecuteSqlAsync(
            $"INSERT INTO relay_tests.probe_writes (event_id, consumer) VALUES ({integrationEvent.EventId}, {ConsumerName})",
            cancellationToken);
        return Result.Success();
    }
}

public sealed class FirstDbContextProbeHandler(CotejoDbContext dbContext, DbContextProbeJournal journal)
    : DbContextProbeHandler(dbContext, journal)
{
    public const string Name = "reconciliation.relay-test-first-probe";

    public override string ConsumerName => Name;
}

public sealed class SecondDbContextProbeHandler(CotejoDbContext dbContext, DbContextProbeJournal journal)
    : DbContextProbeHandler(dbContext, journal)
{
    public const string Name = "closing.relay-test-second-probe";

    public override string ConsumerName => Name;
}

/// <summary>
/// Shared by two relay instances. The first handler run waits (up to <see cref="Timeout"/>) until a
/// second run starts. Within one relay a batch is dispatched sequentially, so while the first run waits,
/// a second run can only come from the other relay, holding a different claimed batch at the same time.
/// </summary>
public sealed class OverlapGate
{
    public static readonly TimeSpan Timeout = TimeSpan.FromSeconds(30);

    private readonly TaskCompletionSource _secondEntered = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private int _entered;

    /// <summary><see langword="true"/> once the second run started while the first was still waiting.</summary>
    public bool Overlapped { get; private set; }

    public readonly ConcurrentDictionary<Guid, int> HandledCount = new();

    public async Task EnterAsync(Guid eventId)
    {
        HandledCount.AddOrUpdate(eventId, 1, (_, count) => count + 1);

        var entered = Interlocked.Increment(ref _entered);
        if (entered == 1)
        {
            var completed = await Task.WhenAny(_secondEntered.Task, Task.Delay(Timeout));
            Overlapped = completed == _secondEntered.Task;
        }
        else if (entered == 2)
        {
            _secondEntered.TrySetResult();
        }
    }
}

/// <summary>Counts every delivery per <see cref="IIntegrationEvent.EventId"/> through the <see cref="OverlapGate"/>.</summary>
public sealed class GatedChargeHandler(OverlapGate gate) : IIntegrationEventHandler<RelayTestChargeRecorded>
{
    public const string Name = "reconciliation.relay-test-gated-charge";

    public string ConsumerName => Name;

    public async ValueTask<Result> HandleAsync(RelayTestChargeRecorded integrationEvent, CancellationToken cancellationToken)
    {
        await gate.EnterAsync(integrationEvent.EventId);
        return Result.Success();
    }
}

/// <summary>Thrown by <see cref="ThrowingChargeHandler"/>; its type name must appear in <c>last_error</c>.</summary>
public sealed class RelayTestHandlerException(string message) : Exception(message);

/// <summary>
/// Singleton settings of <see cref="ThrowingChargeHandler"/>: which charges fail and with what message.
/// </summary>
public sealed class ThrowingChargeSettings
{
    public const string DefaultMessage = "relay test handler blew up";

    /// <summary>Charge ids that make the handler throw; every other charge succeeds.</summary>
    public HashSet<string> FailingChargeIds { get; } = [];

    public string Message { get; set; } = DefaultMessage;
}

/// <summary>Records every delivery, then throws <see cref="RelayTestHandlerException"/> for the configured charges.</summary>
public sealed class ThrowingChargeHandler(DeliveryJournal journal, ThrowingChargeSettings settings)
    : IIntegrationEventHandler<RelayTestChargeRecorded>
{
    public const string Name = "closing.relay-test-throwing-charge";

    public string ConsumerName => Name;

    public ValueTask<Result> HandleAsync(RelayTestChargeRecorded integrationEvent, CancellationToken cancellationToken)
    {
        journal.Record(Name, integrationEvent);
        if (settings.FailingChargeIds.Contains(integrationEvent.ChargeId))
        {
            throw new RelayTestHandlerException(settings.Message);
        }

        return ValueTask.FromResult(Result.Success());
    }
}

/// <summary>Singleton journal of the tenant seen by each <see cref="TenantProbeChargeHandler"/> run.</summary>
public sealed class TenantProbeJournal
{
    private readonly ConcurrentQueue<Guid> _tenants = new();

    public IReadOnlyList<Guid> Tenants => [.. _tenants];

    public void Record(Guid tenantId) => _tenants.Enqueue(tenantId);
}

/// <summary>Records the tenant of its scope (set by the dispatcher from the event, ADR-0012) and fails when it differs from the event's.</summary>
public sealed class TenantProbeChargeHandler(
    Cotejo.Application.Abstractions.MultiTenancy.ITenantContext tenant,
    TenantProbeJournal journal) : IIntegrationEventHandler<RelayTestChargeRecorded>
{
    public const string Name = "ledger.relay-test-tenant-probe";

    public string ConsumerName => Name;

    public ValueTask<Result> HandleAsync(RelayTestChargeRecorded integrationEvent, CancellationToken cancellationToken)
    {
        journal.Record(tenant.TenantId);
        return ValueTask.FromResult(Result.Success());
    }
}
