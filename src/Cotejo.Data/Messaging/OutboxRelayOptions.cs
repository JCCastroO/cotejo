using Cotejo.Application.Abstractions.Messaging;

namespace Cotejo.Data.Messaging;

/// <summary>
/// Settings of <see cref="PostgresOutboxRelay"/>, bound from the <see cref="SectionName"/> configuration
/// section (<c>Outbox:Relay</c>) by <see cref="DependencyInjection.AddData"/>.
/// </summary>
public sealed class OutboxRelayOptions
{
    /// <summary>The configuration section the options are bound from.</summary>
    public const string SectionName = "Outbox:Relay";

    /// <summary>The default <see cref="BatchSize"/>.</summary>
    public const int DefaultBatchSize = 20;

    /// <summary>The default <see cref="MaxAttempts"/>.</summary>
    public const int DefaultMaxAttempts = 10;

    /// <summary>The default <see cref="BaseRetryDelay"/>: 5 seconds.</summary>
    public static readonly TimeSpan DefaultBaseRetryDelay = TimeSpan.FromSeconds(5);

    /// <summary>The default <see cref="MaxRetryDelay"/>: 15 minutes.</summary>
    public static readonly TimeSpan DefaultMaxRetryDelay = TimeSpan.FromMinutes(15);

    /// <summary>The default <see cref="PollingInterval"/>: 1 second.</summary>
    public static readonly TimeSpan DefaultPollingInterval = TimeSpan.FromSeconds(1);

    /// <summary>
    /// Whether <see cref="DependencyInjection.AddOutboxRelay"/> registers <see cref="OutboxRelayHostedService"/>
    /// (task #34). Read once, at registration; a missing key means <see langword="false"/>. Turn it on only
    /// where consumers are idempotent and the database is migrated (ADR-0008 sections 3, 4 and 9).
    /// </summary>
    public bool Enabled { get; set; }

    /// <summary>
    /// Time between two ticks of <see cref="OutboxRelayHostedService"/>; must be positive (task #34). A tick
    /// claims batches until one is not full, so this bounds the latency of a quiet outbox, not throughput.
    /// </summary>
    public TimeSpan PollingInterval { get; set; } = DefaultPollingInterval;

    /// <summary>
    /// The most messages claimed per batch; must be positive. The claim transaction holds their row
    /// locks while every handler of the batch runs, so keep it small to bound lock duration
    /// (ADR-0008 section 5).
    /// </summary>
    public int BatchSize { get; set; } = DefaultBatchSize;

    /// <summary>
    /// Failed attempts after which a message is dead-lettered (<c>dead_at</c> set, never claimed again);
    /// must be positive (task #33). With the defaults, 10 attempts span about an hour.
    /// </summary>
    public int MaxAttempts { get; set; } = DefaultMaxAttempts;

    /// <summary>
    /// Delay before the retry after the first failure; doubled after each further failure up to
    /// <see cref="MaxRetryDelay"/> (<see cref="OutboxRetryBackoff"/>). Must be positive.
    /// </summary>
    public TimeSpan BaseRetryDelay { get; set; } = DefaultBaseRetryDelay;

    /// <summary>The cap of the retry delay; must not be less than <see cref="BaseRetryDelay"/>.</summary>
    public TimeSpan MaxRetryDelay { get; set; } = DefaultMaxRetryDelay;
}
