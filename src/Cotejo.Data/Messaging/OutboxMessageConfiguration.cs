using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Cotejo.Data.Messaging;

/// <summary>
/// Maps <see cref="OutboxMessage"/> to <c>messaging.outbox_messages</c> (task #28). Table, column, key
/// and index names are explicit snake_case: no naming-convention package is used.
/// </summary>
public sealed class OutboxMessageConfiguration : IEntityTypeConfiguration<OutboxMessage>
{
    public const string TableName = "outbox_messages";

    public void Configure(EntityTypeBuilder<OutboxMessage> builder)
    {
        ArgumentNullException.ThrowIfNull(builder);

        builder.ToTable(TableName, MessagingSchema.Name);

        builder.HasKey(message => message.Id).HasName("pk_outbox_messages");

        builder.Property(message => message.Id).HasColumnName("id").ValueGeneratedNever();
        builder.Property(message => message.TenantId).HasColumnName("tenant_id");
        builder.Property(message => message.AggregateType).HasColumnName("aggregate_type");
        builder.Property(message => message.AggregateId).HasColumnName("aggregate_id");
        builder.Property(message => message.Type).HasColumnName("type");
        builder.Property(message => message.Payload).HasColumnName("payload").HasColumnType("jsonb");
        builder.Property(message => message.TraceParent).HasColumnName("traceparent");
        builder.Property(message => message.CreatedAt).HasColumnName("created_at");
        builder.Property(message => message.ProcessedAt).HasColumnName("processed_at");
        builder.Property(message => message.Attempts).HasColumnName("attempts").HasDefaultValue(0);
        builder.Property(message => message.NextAttemptAt).HasColumnName("next_attempt_at").HasDefaultValueSql("now()");
        builder.Property(message => message.LastError).HasColumnName("last_error");
        builder.Property(message => message.DeadAt).HasColumnName("dead_at");

        // Serves the relay's claim query: only pending, live rows that are due.
        builder.HasIndex(message => message.NextAttemptAt)
            .HasDatabaseName("ix_outbox_messages_next_attempt_at")
            .HasFilter("processed_at IS NULL AND dead_at IS NULL");
    }
}
