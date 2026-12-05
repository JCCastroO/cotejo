using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Cotejo.Data.Messaging;

/// <summary>
/// Maps <see cref="ProcessedIntegrationEvent"/> to <c>messaging.processed_integration_events</c> (task #32).
/// Table, column and key names are explicit snake_case. No foreign key to the outbox, so outbox rows can
/// be cleaned up independently (ADR-0008 section 6).
/// </summary>
public sealed class ProcessedIntegrationEventConfiguration : IEntityTypeConfiguration<ProcessedIntegrationEvent>
{
    public const string TableName = "processed_integration_events";

    public void Configure(EntityTypeBuilder<ProcessedIntegrationEvent> builder)
    {
        ArgumentNullException.ThrowIfNull(builder);

        builder.ToTable(TableName, MessagingSchema.Name);

        builder.HasKey(row => new { row.ConsumerName, row.EventId }).HasName("pk_processed_integration_events");

        builder.Property(row => row.ConsumerName).HasColumnName("consumer_name");
        builder.Property(row => row.EventId).HasColumnName("event_id").ValueGeneratedNever();
        builder.Property(row => row.ProcessedAt).HasColumnName("processed_at");
    }
}
