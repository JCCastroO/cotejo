using Cotejo.Application.Abstractions.Messaging;
using Cotejo.Domain.Results;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace Cotejo.Data.Messaging;

/// <summary>
/// The PostgreSQL <see cref="IConsumerExecution"/> (ADR-0008 section 4, task #32): runs a consumer handler
/// at most once per <c>(consumer name, event id)</c>, inside a transaction on the scoped
/// <see cref="CotejoDbContext"/> that also records the key in <c>messaging.processed_integration_events</c>.
/// Registered scoped by <see cref="DependencyInjection.AddData"/>, so the dispatcher resolves it in each
/// handler's own scope, on the same context the handler uses.
/// </summary>
/// <remarks>
/// <para>
/// One delivery runs inside <c>Database.CreateExecutionStrategy()</c> (ADR-0005): begin a transaction
/// (Read Committed, the PostgreSQL default); <c>INSERT ... ON CONFLICT (consumer_name, event_id) DO
/// NOTHING</c>; if no row was inserted the key already exists, so the handler is skipped and the empty
/// transaction commits; otherwise run the handler, save its pending tracked changes and commit them
/// together with the key. A failed result or an exception rolls everything back, key included, so the
/// event is processed again when it is redelivered.
/// </para>
/// <para>
/// The key is claimed <b>before</b> the handler runs, as ADR-0008 section 4 requires, rather than checked
/// with a <c>SELECT</c> and inserted after it: a concurrent delivery of the same event to the same consumer
/// blocks on the conflicting insert until the first transaction ends, then inserts nothing and is skipped
/// if the first committed, or runs the handler if the first rolled back. The primary-key conflict is
/// therefore absorbed by <c>ON CONFLICT</c> and never surfaces as a failure (a caught unique violation
/// would abort the PostgreSQL transaction). The key is raw SQL, not a tracked entity, so a duplicate is
/// known before the handler's side effects, not at <c>SaveChanges</c>.
/// </para>
/// <para>
/// <b>Only side effects written through this scope's <see cref="CotejoDbContext"/> are covered.</b> Effects
/// outside it (HTTP calls, files, cache, a broker, another connection) are not rolled back with a failed
/// delivery and may run again on a redelivery; such handlers must be idempotent on their own.
/// </para>
/// <para>
/// A transient failure re-runs the whole delivery (transaction, key and handler) on a cleared change
/// tracker, so the handler's tracked changes of the failed attempt are not saved twice. The handler must
/// not begin a transaction of its own on the context.
/// </para>
/// </remarks>
public sealed partial class EfCoreConsumerExecution(
    CotejoDbContext dbContext,
    TimeProvider timeProvider,
    ILogger<EfCoreConsumerExecution> logger) : IConsumerExecution
{
    /// <inheritdoc />
    public async Task<Result> RunOnceAsync(
        string consumerName,
        Guid eventId,
        Func<CancellationToken, ValueTask<Result>> handle,
        CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(consumerName);
        ArgumentNullException.ThrowIfNull(handle);

        var attempt = 0;
        var strategy = dbContext.Database.CreateExecutionStrategy();
        return await strategy.ExecuteAsync(
            async token =>
            {
                if (attempt++ > 0)
                {
                    // A retried delivery starts from scratch: drop what the failed attempt tracked.
                    dbContext.ChangeTracker.Clear();
                }

                return await RunInTransactionAsync(consumerName, eventId, handle, token).ConfigureAwait(false);
            },
            cancellationToken).ConfigureAwait(false);
    }

    private async Task<Result> RunInTransactionAsync(
        string consumerName,
        Guid eventId,
        Func<CancellationToken, ValueTask<Result>> handle,
        CancellationToken cancellationToken)
    {
        await using var transaction = await dbContext.Database.BeginTransactionAsync(cancellationToken).ConfigureAwait(false);

        var processedAt = timeProvider.GetUtcNow();
        // The schema and table names are messaging.processed_integration_events
        // (MessagingSchema, ProcessedIntegrationEventConfiguration).
        var inserted = await dbContext.Database.ExecuteSqlAsync(
            $"""
            INSERT INTO messaging.processed_integration_events (consumer_name, event_id, processed_at)
            VALUES ({consumerName}, {eventId}, {processedAt})
            ON CONFLICT (consumer_name, event_id) DO NOTHING
            """,
            cancellationToken).ConfigureAwait(false);

        if (inserted == 0)
        {
            await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
            LogSkipped(consumerName, eventId);
            return Result.Success();
        }

        Result result;
        try
        {
            result = await handle(cancellationToken).ConfigureAwait(false);
            if (result.IsSuccess)
            {
                await dbContext.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
                await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
                return result;
            }
        }
        catch
        {
            // Disposing the transaction rolls it back; the tracked changes of the handler go with it.
            dbContext.ChangeTracker.Clear();
            throw;
        }

        // The handler's failure is the outcome, even if the token was cancelled meanwhile: clear first and
        // roll back without the token, so a cancellation cannot replace the result or skip the clean-up.
        dbContext.ChangeTracker.Clear();
        await transaction.RollbackAsync(CancellationToken.None).ConfigureAwait(false);
        return result;
    }

    [LoggerMessage(
        EventId = DataLogEvents.ConsumerDeliverySkipped,
        Level = LogLevel.Debug,
        Message = "Consumer {ConsumerName} already processed integration event {EventId}; the delivery is skipped")]
    private partial void LogSkipped(string consumerName, Guid eventId);
}
