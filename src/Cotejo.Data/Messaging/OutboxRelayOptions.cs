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

    /// <summary>
    /// The most messages claimed per batch; must be positive. The claim transaction holds their row
    /// locks while every handler of the batch runs, so keep it small to bound lock duration
    /// (ADR-0008 section 5).
    /// </summary>
    public int BatchSize { get; set; } = DefaultBatchSize;
}
