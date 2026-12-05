using Cotejo.Application.Abstractions.Messaging;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace Cotejo.Data.Messaging;

/// <summary>
/// The PostgreSQL <see cref="IOutboxRelay"/> (ADR-0008 sections 3 and 5, task #31): PostgreSQL is the
/// queue. Each call claims one batch of due outbox rows with <c>FOR UPDATE SKIP LOCKED</c>, delivers
/// each message through the <see cref="IIntegrationEventDispatcher"/> and commits the claim.
/// </summary>
/// <remarks>
/// <para>
/// One batch runs in a DI scope of its own, on that scope's <see cref="CotejoDbContext"/>, inside
/// <c>Database.CreateExecutionStrategy()</c> (ADR-0005): begin a transaction, claim, dispatch every
/// claimed message, commit. A transient failure re-runs the whole batch, which at-least-once delivery
/// already tolerates.
/// </para>
/// <para>
/// The claim transaction stays open while the handlers run, so its row locks keep every other relay
/// from claiming the same messages (<c>SKIP LOCKED</c> makes them take the next rows instead of
/// waiting). Handlers do not use the claim connection: the dispatcher runs each one in its own DI scope,
/// with its own pooled <see cref="CotejoDbContext"/>, connection and transaction. A batch therefore
/// uses one claim connection plus one per running handler.
/// </para>
/// <para>
/// A message is marked processed (<c>processed_at</c>) only when every handler succeeded. Otherwise it
/// stays pending with <c>attempts</c> incremented and <c>last_error</c> set, and is claimed again by a
/// later batch: retries, backoff and dead-lettering are a follow-up. A message whose type is unknown or
/// whose payload cannot be deserialized is logged as an error and left pending the same way. A crash
/// after a handler commits and before the claim commits redelivers the message, so consumers must be
/// idempotent.
/// </para>
/// </remarks>
public sealed partial class PostgresOutboxRelay(
    IServiceScopeFactory scopeFactory,
    IntegrationEventRegistry registry,
    IIntegrationEventDispatcher dispatcher,
    TimeProvider timeProvider,
    IOptions<OutboxRelayOptions> options,
    ILogger<PostgresOutboxRelay> logger) : IOutboxRelay
{
    /// <inheritdoc />
    public async Task<int> ProcessBatchAsync(CancellationToken cancellationToken)
    {
        var batchSize = options.Value.BatchSize;
        if (batchSize <= 0)
        {
            throw new InvalidOperationException(
                $"{OutboxRelayOptions.SectionName}:{nameof(OutboxRelayOptions.BatchSize)} must be positive; it is {batchSize}.");
        }

        await using var scope = scopeFactory.CreateAsyncScope();
        var dbContext = scope.ServiceProvider.GetRequiredService<CotejoDbContext>();
        var strategy = dbContext.Database.CreateExecutionStrategy();

        return await strategy.ExecuteAsync(
            token => ClaimAndDispatchAsync(dbContext, batchSize, token),
            cancellationToken).ConfigureAwait(false);
    }

    private async Task<int> ClaimAndDispatchAsync(CotejoDbContext dbContext, int batchSize, CancellationToken cancellationToken)
    {
        await using var transaction = await dbContext.Database.BeginTransactionAsync(cancellationToken).ConfigureAwait(false);

        // Sent as written (not composed by EF Core): FOR UPDATE must stay on the outermost SELECT.
        // The schema and table names are messaging.outbox_messages (MessagingSchema, OutboxMessageConfiguration).
        var messages = await dbContext.Set<OutboxMessage>()
            .FromSql($"""
                SELECT *
                FROM messaging.outbox_messages
                WHERE processed_at IS NULL AND dead_at IS NULL AND next_attempt_at <= now()
                ORDER BY id
                LIMIT {batchSize}
                FOR UPDATE SKIP LOCKED
                """)
            .AsNoTracking()
            .ToListAsync(cancellationToken)
            .ConfigureAwait(false);

        foreach (var message in messages)
        {
            await DeliverAsync(dbContext, message, cancellationToken).ConfigureAwait(false);
        }

        await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
        return messages.Count;
    }

    private async Task DeliverAsync(CotejoDbContext dbContext, OutboxMessage message, CancellationToken cancellationToken)
    {
        var deserialized = registry.Deserialize(message.Type, message.Payload);
        if (deserialized.IsFailure)
        {
            LogUndeliverable(message.Id, message.Type, deserialized.Error.Code, deserialized.Error.Message);
            await RecordFailureAsync(
                dbContext,
                message.Id,
                $"{deserialized.Error.Code}: {deserialized.Error.Message}",
                cancellationToken).ConfigureAwait(false);
            return;
        }

        var results = await dispatcher.DispatchAsync(deserialized.Value, cancellationToken).ConfigureAwait(false);
        var failures = results.Where(result => !result.IsSuccess).ToList();
        if (failures.Count == 0)
        {
            var processedAt = timeProvider.GetUtcNow();
            await dbContext.Set<OutboxMessage>()
                .Where(row => row.Id == message.Id)
                .ExecuteUpdateAsync(setters => setters.SetProperty(row => row.ProcessedAt, processedAt), cancellationToken)
                .ConfigureAwait(false);
            LogProcessed(message.Id, message.Type, results.Count);
            return;
        }

        foreach (var failure in failures)
        {
            LogHandlerFailed(failure.Exception, message.Id, message.Type, failure.ConsumerName, failure.HandlerType.FullName, failure.ErrorMessage);
        }

        var lastError = string.Join(
            "; ",
            failures.Select(failure => $"{failure.ConsumerName ?? failure.HandlerType.FullName}: {failure.ErrorMessage}"));
        await RecordFailureAsync(dbContext, message.Id, lastError, cancellationToken).ConfigureAwait(false);
    }

    private static Task RecordFailureAsync(CotejoDbContext dbContext, Guid messageId, string lastError, CancellationToken cancellationToken) =>
        dbContext.Set<OutboxMessage>()
            .Where(row => row.Id == messageId)
            .ExecuteUpdateAsync(
                setters => setters
                    .SetProperty(row => row.Attempts, row => row.Attempts + 1)
                    .SetProperty(row => row.LastError, lastError),
                cancellationToken);

    [LoggerMessage(
        Level = LogLevel.Error,
        Message = "Outbox message {MessageId} of type {EventType} cannot be delivered and stays unprocessed: {ErrorCode} {ErrorMessage}")]
    private partial void LogUndeliverable(Guid messageId, string eventType, string errorCode, string errorMessage);

    [LoggerMessage(
        Level = LogLevel.Warning,
        Message = "Handler {ConsumerName} ({HandlerType}) failed on outbox message {MessageId} of type {EventType}; the message stays unprocessed: {ErrorMessage}")]
    private partial void LogHandlerFailed(
        Exception? exception,
        Guid messageId,
        string eventType,
        string? consumerName,
        string? handlerType,
        string? errorMessage);

    [LoggerMessage(
        Level = LogLevel.Debug,
        Message = "Outbox message {MessageId} of type {EventType} processed by {HandlerCount} handler(s)")]
    private partial void LogProcessed(Guid messageId, string eventType, int handlerCount);
}
