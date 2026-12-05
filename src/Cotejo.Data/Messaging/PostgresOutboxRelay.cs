using System.Diagnostics;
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
/// A message is marked processed (<c>processed_at</c>) only when every handler succeeded. Otherwise
/// (task #33) <c>attempts</c> is incremented, <c>last_error</c> is set to the failures (exception type
/// and message, or error code and message; NUL and lone surrogates replaced with U+FFFD; truncated to
/// <see cref="MaxLastErrorLength"/> characters) and
/// <c>next_attempt_at</c> is moved to now plus <see cref="OutboxRetryBackoff"/> of the new attempt count,
/// so the message is claimed again only after its backoff. When the new attempt count reaches
/// <see cref="OutboxRelayOptions.MaxAttempts"/>, <c>dead_at</c> is set instead and the message is never
/// claimed again. A message whose type is unknown or whose payload cannot be deserialized cannot succeed
/// on a retry, so it is dead-lettered at once. One failing message never stops the rest of the batch.
/// "Now" is the injected <see cref="TimeProvider"/>, the same clock that stamps <c>processed_at</c>.
/// </para>
/// <para>
/// A crash after a handler commits and before the claim commits redelivers the message, so consumers
/// must be idempotent.
/// </para>
/// </remarks>
public sealed partial class PostgresOutboxRelay(
    IServiceScopeFactory scopeFactory,
    IntegrationEventRegistry registry,
    IIntegrationEventDispatcher dispatcher,
    TimeProvider timeProvider,
    IOptions<OutboxRelayOptions> options,
    OutboxMetrics metrics,
    ILogger<PostgresOutboxRelay> logger) : IOutboxRelay
{
    /// <summary>The most characters stored in <c>last_error</c>; longer errors are truncated.</summary>
    public const int MaxLastErrorLength = 2000;

    /// <inheritdoc />
    public async Task<int> ProcessBatchAsync(CancellationToken cancellationToken)
    {
        var settings = options.Value;
        if (settings.BatchSize <= 0)
        {
            throw new InvalidOperationException(
                $"{OutboxRelayOptions.SectionName}:{nameof(OutboxRelayOptions.BatchSize)} must be positive; it is {settings.BatchSize}.");
        }

        await using var scope = scopeFactory.CreateAsyncScope();
        var dbContext = scope.ServiceProvider.GetRequiredService<CotejoDbContext>();
        var strategy = dbContext.Database.CreateExecutionStrategy();

        var claimed = await strategy.ExecuteAsync(
            token => ClaimAndDispatchAsync(dbContext, settings, token),
            cancellationToken).ConfigureAwait(false);

        // One cheap COUNT per batch (served by the partial index on next_attempt_at, which covers exactly
        // these rows), cached for the pending gauge. The gauge callback itself never queries.
        var pending = await dbContext.Set<OutboxMessage>()
            .CountAsync(row => row.ProcessedAt == null && row.DeadAt == null, cancellationToken)
            .ConfigureAwait(false);
        metrics.SetPending(pending);
        return claimed;
    }

    private async Task<int> ClaimAndDispatchAsync(CotejoDbContext dbContext, OutboxRelayOptions settings, CancellationToken cancellationToken)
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
                LIMIT {settings.BatchSize}
                FOR UPDATE SKIP LOCKED
                """)
            .AsNoTracking()
            .ToListAsync(cancellationToken)
            .ConfigureAwait(false);

        foreach (var message in messages)
        {
            await DeliverAsync(dbContext, settings, message, cancellationToken).ConfigureAwait(false);
        }

        await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
        return messages.Count;
    }

    // Async on purpose: the Activity.Current it sets for the dispatch is restored for the caller on return.
    private async Task DeliverAsync(CotejoDbContext dbContext, OutboxRelayOptions settings, OutboxMessage message, CancellationToken cancellationToken)
    {
        using var activity = OutboxTelemetry.StartDispatch(message.Id, message.Type, message.TraceParent, message.Attempts + 1);
        using var logScope = logger.BeginScope(new Dictionary<string, object?>
        {
            ["EventId"] = message.Id,
            ["EventType"] = message.Type,
        });

        try
        {
            var failure = await DeliverInActivityAsync(dbContext, settings, message, cancellationToken).ConfigureAwait(false);
            if (failure is not null)
            {
                activity?.SetStatus(ActivityStatusCode.Error, failure);
            }
        }
        catch (Exception exception)
        {
            activity?.SetStatus(ActivityStatusCode.Error, exception.Message);
            throw;
        }
    }

    /// <returns><see langword="null"/> when every handler succeeded; otherwise why the delivery failed.</returns>
    private async Task<string?> DeliverInActivityAsync(CotejoDbContext dbContext, OutboxRelayOptions settings, OutboxMessage message, CancellationToken cancellationToken)
    {
        // Tag values come from the closed set of registered event names; a stored type outside it is "unknown".
        var metricEventType = registry.TryGetType(message.Type, out _) ? message.Type : OutboxTelemetry.UnknownEventType;
        var deserialized = registry.Deserialize(message.Type, message.Payload);
        if (deserialized.IsFailure)
        {
            LogUndeliverable(message.Id, message.Type, deserialized.Error.Code, deserialized.Error.Message);
            var undeliverable = $"{deserialized.Error.Code}: {deserialized.Error.Message}";
            await DeadLetterAsync(dbContext, message, undeliverable, cancellationToken).ConfigureAwait(false);
            metrics.RecordFailed(metricEventType);
            metrics.RecordDeadLettered(metricEventType);
            return undeliverable;
        }

        var results = await dispatcher.DispatchAsync(deserialized.Value, cancellationToken).ConfigureAwait(false);
        foreach (var handled in results.Where(result => result.IsSuccess))
        {
            LogHandled(message.Id, message.Type, handled.ConsumerName, handled.HandlerType.FullName);
        }

        var failures = results.Where(result => !result.IsSuccess).ToList();
        if (failures.Count == 0)
        {
            var processedAt = timeProvider.GetUtcNow();
            await dbContext.Set<OutboxMessage>()
                .Where(row => row.Id == message.Id)
                .ExecuteUpdateAsync(setters => setters.SetProperty(row => row.ProcessedAt, processedAt), cancellationToken)
                .ConfigureAwait(false);
            metrics.RecordPublished(metricEventType);
            LogProcessed(message.Id, message.Type, results.Count);
            return null;
        }

        foreach (var failure in failures)
        {
            LogHandlerFailed(failure.Exception, message.Id, message.Type, failure.ConsumerName, failure.HandlerType.FullName, failure.ErrorMessage);
        }

        metrics.RecordFailed(metricEventType);
        var lastError = string.Join("; ", failures.Select(DescribeFailure));
        var attempts = message.Attempts + 1;
        if (attempts >= settings.MaxAttempts)
        {
            LogDeadLettered(message.Id, message.Type, attempts);
            await DeadLetterAsync(dbContext, message, lastError, cancellationToken).ConfigureAwait(false);
            metrics.RecordDeadLettered(metricEventType);
            return lastError;
        }

        var nextAttemptAt = timeProvider.GetUtcNow() + OutboxRetryBackoff.Delay(attempts, settings.BaseRetryDelay, settings.MaxRetryDelay);
        var storableError = ToStorableLastError(lastError);
        await dbContext.Set<OutboxMessage>()
            .Where(row => row.Id == message.Id)
            .ExecuteUpdateAsync(
                setters => setters
                    .SetProperty(row => row.Attempts, attempts)
                    .SetProperty(row => row.LastError, storableError)
                    .SetProperty(row => row.NextAttemptAt, nextAttemptAt),
                cancellationToken)
            .ConfigureAwait(false);
        return lastError;
    }

    private Task DeadLetterAsync(CotejoDbContext dbContext, OutboxMessage message, string lastError, CancellationToken cancellationToken)
    {
        var attempts = message.Attempts + 1;
        var deadAt = timeProvider.GetUtcNow();
        var storableError = ToStorableLastError(lastError);
        return dbContext.Set<OutboxMessage>()
            .Where(row => row.Id == message.Id)
            .ExecuteUpdateAsync(
                setters => setters
                    .SetProperty(row => row.Attempts, attempts)
                    .SetProperty(row => row.LastError, storableError)
                    .SetProperty(row => row.DeadAt, deadAt),
                cancellationToken);
    }

    private static string DescribeFailure(IntegrationEventHandlerResult failure)
    {
        var consumer = failure.ConsumerName ?? failure.HandlerType.FullName;
        return failure.Exception is null
            ? $"{consumer}: {failure.ErrorMessage}"
            : $"{consumer}: {failure.Exception.GetType().FullName}: {failure.Exception.Message}";
    }

    /// <summary>
    /// Makes an error storable in <c>last_error</c> (PostgreSQL <c>text</c>): replaces NUL (<c>\0</c>, rejected
    /// by PostgreSQL with SQLSTATE 22021) and lone UTF-16 surrogates (not valid UTF-8) with U+FFFD, then
    /// truncates to <see cref="MaxLastErrorLength"/> without cutting a surrogate pair. Any error text
    /// therefore writes cleanly, so a failure UPDATE never aborts the claim transaction and rolls back the
    /// rest of the batch.
    /// </summary>
    private static string ToStorableLastError(string error)
    {
        // One character past the limit is enough to know whether the last kept one starts a pair.
        var span = error.AsSpan(0, Math.Min(error.Length, MaxLastErrorLength + 1));
        var chars = new char[span.Length];
        for (var i = 0; i < span.Length; i++)
        {
            var c = span[i];
            if (c == '\0')
            {
                chars[i] = '�';
            }
            else if (char.IsHighSurrogate(c) && i + 1 < span.Length && char.IsLowSurrogate(span[i + 1]))
            {
                chars[i] = c;
                chars[++i] = span[i];
            }
            else if (char.IsSurrogate(c))
            {
                // Lone (or reversed) surrogate. One cut off by the span end sits past the limit and is dropped below.
                chars[i] = '�';
            }
            else
            {
                chars[i] = c;
            }
        }

        var length = chars.Length;
        if (length > MaxLastErrorLength)
        {
            // Do not cut a (now always valid) surrogate pair in half.
            length = char.IsHighSurrogate(chars[MaxLastErrorLength - 1]) ? MaxLastErrorLength - 1 : MaxLastErrorLength;
        }

        return new string(chars, 0, length);
    }

    [LoggerMessage(
        EventId = DataLogEvents.OutboxMessageUndeliverable,
        Level = LogLevel.Error,
        Message = "Outbox message {EventId} of type {EventType} cannot be delivered and is dead-lettered: {ErrorCode} {ErrorMessage}")]
    private partial void LogUndeliverable(Guid eventId, string eventType, string errorCode, string errorMessage);

    [LoggerMessage(
        EventId = DataLogEvents.OutboxHandlerFailed,
        Level = LogLevel.Warning,
        Message = "Handler {ConsumerName} ({HandlerType}) failed on outbox message {EventId} of type {EventType}; the message stays unprocessed: {ErrorMessage}")]
    private partial void LogHandlerFailed(
        Exception? exception,
        Guid eventId,
        string eventType,
        string? consumerName,
        string? handlerType,
        string? errorMessage);

    [LoggerMessage(
        EventId = DataLogEvents.OutboxMessageDeadLettered,
        Level = LogLevel.Error,
        Message = "Outbox message {EventId} of type {EventType} failed {Attempts} attempt(s) and is dead-lettered")]
    private partial void LogDeadLettered(Guid eventId, string eventType, int attempts);

    [LoggerMessage(
        EventId = DataLogEvents.OutboxMessageProcessed,
        Level = LogLevel.Debug,
        Message = "Outbox message {EventId} of type {EventType} processed by {HandlerCount} handler(s)")]
    private partial void LogProcessed(Guid eventId, string eventType, int handlerCount);

    [LoggerMessage(
        EventId = DataLogEvents.OutboxMessageHandled,
        Level = LogLevel.Debug,
        Message = "Outbox message {EventId} of type {EventType} handled by {ConsumerName} ({HandlerType})")]
    private partial void LogHandled(Guid eventId, string eventType, string? consumerName, string? handlerType);
}
