using Cotejo.Application.Abstractions.Messaging;
using Cotejo.Application.Ledger.IntegrationEvents;
using Cotejo.Domain.Results;
using Microsoft.EntityFrameworkCore;

namespace Cotejo.Data.IntegrationTests.Messaging.Fixtures;

/// <summary>
/// The side-effect table of the consumer guard tests: one row per handler body that wrote through its
/// scoped <see cref="CotejoDbContext"/>. Created by the test with raw SQL; not in the production model.
/// </summary>
public static class GuardSideEffects
{
    public const string CreateTableSql =
        "CREATE SCHEMA guard_tests; CREATE TABLE guard_tests.side_effects (event_id uuid NOT NULL, consumer text NOT NULL);";

    public static Task WriteAsync(CotejoDbContext dbContext, Guid eventId, string consumer, CancellationToken cancellationToken) =>
        dbContext.Database.ExecuteSqlAsync(
            $"INSERT INTO guard_tests.side_effects (event_id, consumer) VALUES ({eventId}, {consumer})",
            cancellationToken);

    public static Task<List<(Guid EventId, string Consumer)>> ReadAsync(MigratedDatabase database) =>
        database.QueryAsync(
            "SELECT event_id, consumer FROM guard_tests.side_effects",
            reader => (reader.GetGuid(0), reader.GetString(1)));

    public static Task<List<(string Consumer, Guid EventId)>> ReadKeysAsync(MigratedDatabase database) =>
        database.QueryAsync(
            "SELECT consumer_name, event_id FROM messaging.processed_integration_events",
            reader => (reader.GetString(0), reader.GetGuid(1)));
}

/// <summary>How <see cref="SideEffectChargeHandler"/> ends, after writing its side effect.</summary>
public enum GuardOutcome
{
    Succeed,
    FailResult,
    Throw,
}

/// <summary>Singleton switch read by <see cref="SideEffectChargeHandler"/>.</summary>
public sealed class GuardOutcomeSwitch
{
    public const string ErrorCode = "GuardTest.Failed";
    public const string ExceptionMessage = "guard test handler threw";

    public volatile GuardOutcome Outcome = GuardOutcome.Succeed;
}

/// <summary>
/// Records the run, writes a side effect through its scoped <see cref="CotejoDbContext"/>, then succeeds,
/// returns a failed result or throws, as the <see cref="GuardOutcomeSwitch"/> says.
/// </summary>
public sealed class SideEffectChargeHandler(CotejoDbContext dbContext, DeliveryJournal journal, GuardOutcomeSwitch outcome)
    : IIntegrationEventHandler<RelayTestChargeRecorded>
{
    public const string Name = "reconciliation.guard-test-side-effect";

    public string ConsumerName => Name;

    public async ValueTask<Result> HandleAsync(RelayTestChargeRecorded integrationEvent, CancellationToken cancellationToken)
    {
        journal.Record(Name, integrationEvent);
        await GuardSideEffects.WriteAsync(dbContext, integrationEvent.EventId, Name, cancellationToken);

        return outcome.Outcome switch
        {
            GuardOutcome.FailResult => Result.Failure(Error.Unexpected(GuardOutcomeSwitch.ErrorCode, "switched to fail")),
            GuardOutcome.Throw => throw new InvalidOperationException(GuardOutcomeSwitch.ExceptionMessage),
            _ => Result.Success(),
        };
    }
}

/// <summary>A second consumer of the same event, writing the same kind of side effect and always succeeding.</summary>
public sealed class OtherSideEffectChargeHandler(CotejoDbContext dbContext, DeliveryJournal journal)
    : IIntegrationEventHandler<RelayTestChargeRecorded>
{
    public const string Name = "closing.guard-test-side-effect";

    public string ConsumerName => Name;

    public async ValueTask<Result> HandleAsync(RelayTestChargeRecorded integrationEvent, CancellationToken cancellationToken)
    {
        journal.Record(Name, integrationEvent);
        await GuardSideEffects.WriteAsync(dbContext, integrationEvent.EventId, Name, cancellationToken);
        return Result.Success();
    }
}

/// <summary>
/// Holds every <see cref="GatedSideEffectChargeHandler"/> run inside its handler body until
/// <see cref="Release"/>, so a test can start a second delivery while the first one's transaction is open.
/// </summary>
public sealed class GuardGate
{
    public static readonly TimeSpan Timeout = TimeSpan.FromSeconds(30);

    private readonly TaskCompletionSource _firstEntered = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly TaskCompletionSource _released = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private int _entered;

    /// <summary>How many handler bodies started.</summary>
    public int Entered => Volatile.Read(ref _entered);

    /// <summary>Completes when the first handler body has started (its guard key is inserted, not committed).</summary>
    public Task FirstEntered => _firstEntered.Task;

    public void Release() => _released.TrySetResult();

    public async Task EnterAsync()
    {
        Interlocked.Increment(ref _entered);
        _firstEntered.TrySetResult();
        await _released.Task.WaitAsync(Timeout);
    }
}

/// <summary>Writes a side effect, then waits at the <see cref="GuardGate"/> before succeeding.</summary>
public sealed class GatedSideEffectChargeHandler(CotejoDbContext dbContext, GuardGate gate)
    : IIntegrationEventHandler<RelayTestChargeRecorded>
{
    public const string Name = "reconciliation.guard-test-gated-side-effect";

    public string ConsumerName => Name;

    public async ValueTask<Result> HandleAsync(RelayTestChargeRecorded integrationEvent, CancellationToken cancellationToken)
    {
        await GuardSideEffects.WriteAsync(dbContext, integrationEvent.EventId, Name, cancellationToken);
        await gate.EnterAsync();
        return Result.Success();
    }
}
