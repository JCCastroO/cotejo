using Cotejo.Data.Seeding;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace Cotejo.Data.Messaging;

/// <summary>
/// Development seed for the messaging tables (ADR-0008 section 9, task #56): outbox rows in three states
/// (processed, dead-lettered, pending) and matching <c>processed_integration_events</c> rows.
/// </summary>
/// <remarks>
/// A seeded row can never be claimed or dispatched, and never suppresses a real delivery: the event type is
/// <c>devseed.*</c> (unknown to the registry), the pending row's <c>next_attempt_at</c> is far in the future
/// (not <c>infinity</c>), and the consumer names are <c>devseed.*</c>. Ids are fixed and not UUID v7-shaped.
/// </remarks>
internal sealed partial class MessagingDevelopmentSeeder(ILogger<MessagingDevelopmentSeeder> logger) : IDevelopmentSeeder
{
    public const string SeederName = "messaging";
    public const string AggregateType = "DevSeed";
    public const string ProcessedEventType = "devseed.charge-recorded.v1";
    public const string DeadEventType = "devseed.charge-rejected.v1";
    public const string PendingEventType = "devseed.charge-pending.v1";
    public const string ConsumerPrefix = "devseed.";

    public static readonly Guid TenantId = new("00000000-5eed-0000-0000-000000000001");
    public static readonly Guid ProcessedId = new("00000000-5eed-0000-0000-000000000011");
    public static readonly Guid DeadId = new("00000000-5eed-0000-0000-000000000012");
    public static readonly Guid PendingId = new("00000000-5eed-0000-0000-000000000013");

    public static readonly DateTimeOffset CreatedAt = new(2026, 1, 1, 12, 0, 0, TimeSpan.Zero);
    public static readonly DateTimeOffset ProcessedAt = new(2026, 1, 1, 12, 0, 5, TimeSpan.Zero);
    public static readonly DateTimeOffset DeadAt = new(2026, 1, 1, 13, 0, 0, TimeSpan.Zero);
    public static readonly DateTimeOffset PendingNextAttemptAt = new(2100, 1, 1, 0, 0, 0, TimeSpan.Zero);

    public string Name => SeederName;

    public async Task SeedAsync(CotejoDbContext context, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(context);

        var inserted = 0;
        inserted += await InsertOutboxAsync(context, ProcessedId, ProcessedEventType, CreatedAt, ProcessedAt, 1, null, null, CreatedAt, cancellationToken).ConfigureAwait(false);
        inserted += await InsertOutboxAsync(context, DeadId, DeadEventType, CreatedAt, null, 5, "devseed: simulated permanent handler failure", DeadAt, CreatedAt, cancellationToken).ConfigureAwait(false);
        inserted += await InsertOutboxAsync(context, PendingId, PendingEventType, CreatedAt, null, 0, null, null, PendingNextAttemptAt, cancellationToken).ConfigureAwait(false);

        inserted += await InsertProcessedAsync(context, "devseed.ledger-projection", ProcessedId, ProcessedAt, cancellationToken).ConfigureAwait(false);
        inserted += await InsertProcessedAsync(context, "devseed.audit-trail", ProcessedId, ProcessedAt, cancellationToken).ConfigureAwait(false);

        LogSeeded(logger, Name, inserted);
    }

    private static Task<int> InsertOutboxAsync(
        CotejoDbContext context,
        Guid id,
        string type,
        DateTimeOffset createdAt,
        DateTimeOffset? processedAt,
        int attempts,
        string? lastError,
        DateTimeOffset? deadAt,
        DateTimeOffset nextAttemptAt,
        CancellationToken cancellationToken)
    {
        const string payload = "{\"seed\":true}";

        return context.Database.ExecuteSqlAsync(
            $"""
            INSERT INTO messaging.outbox_messages
                (id, tenant_id, aggregate_type, aggregate_id, type, payload, traceparent,
                 created_at, processed_at, attempts, next_attempt_at, last_error, dead_at)
            VALUES
                ({id}, {TenantId}, {AggregateType}, {id}, {type}, CAST({payload} AS jsonb), NULL,
                 {createdAt}, {processedAt}, {attempts}, {nextAttemptAt}, {lastError}, {deadAt})
            ON CONFLICT (id) DO NOTHING
            """,
            cancellationToken);
    }

    private static Task<int> InsertProcessedAsync(
        CotejoDbContext context,
        string consumerName,
        Guid eventId,
        DateTimeOffset processedAt,
        CancellationToken cancellationToken) =>
        context.Database.ExecuteSqlAsync(
            $"""
            INSERT INTO messaging.processed_integration_events (consumer_name, event_id, processed_at)
            VALUES ({consumerName}, {eventId}, {processedAt})
            ON CONFLICT (consumer_name, event_id) DO NOTHING
            """,
            cancellationToken);

    [LoggerMessage(
        EventId = DataLogEvents.DevelopmentSeeded,
        Level = LogLevel.Information,
        Message = "Development seeder {Seeder} inserted {RowsInserted} rows")]
    private static partial void LogSeeded(ILogger logger, string seeder, int rowsInserted);
}
