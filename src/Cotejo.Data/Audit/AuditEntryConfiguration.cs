using Cotejo.Domain.Audit;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Cotejo.Data.Audit;

/// <summary>
/// Maps <see cref="AuditEntry"/> to <c>audit.audit_entries</c> (ADR-0013 section 7). Table, column, key and index names
/// are explicit snake_case. <see cref="AuditEntry"/> is not tenant-owned: <c>tenant_id</c> is a plain column and there
/// is no query filter, because the trail is cross-tenant platform data (ADR-0012). The migration also installs the
/// immutability trigger that backs the one-year minimum retention.
/// </summary>
public sealed class AuditEntryConfiguration : IEntityTypeConfiguration<AuditEntry>
{
    public const string TableName = "audit_entries";

    public const string OperationIndexName = "ix_audit_entries_operation_id";

    public void Configure(EntityTypeBuilder<AuditEntry> builder)
    {
        ArgumentNullException.ThrowIfNull(builder);

        builder.ToTable(
            TableName,
            AuditSchema.Name,
            table => table.HasComment(
                "Immutable audit trail of Tenancy operations (ADR-0013 section 7, ADR-0014 section 8). Append-only; "
                + "entries are kept at least 1 year (a trigger rejects any update and any delete of a younger row). "
                + "Cotejo operators only: no tenant has access. actor_subject is personal data."));

        builder.HasKey(entry => entry.Id).HasName("pk_audit_entries");
        builder.Ignore(entry => entry.DomainEvents);

        builder.Property(entry => entry.Id).HasColumnName("id").ValueGeneratedNever();
        builder.Property(entry => entry.TenantId).HasColumnName("tenant_id");
        builder.Property(entry => entry.OperationId).HasColumnName("operation_id");
        builder.Property(entry => entry.Category).HasColumnName("category").HasMaxLength(AuditEntry.CodeMaxLength);
        builder.Property(entry => entry.Phase).HasColumnName("phase").HasMaxLength(AuditEntry.CodeMaxLength);
        builder.Property(entry => entry.Action).HasColumnName("action").HasMaxLength(AuditEntry.CodeMaxLength);
        builder.Property(entry => entry.ClientId).HasColumnName("client_id").HasMaxLength(AuditEntry.IdentifierMaxLength);
        builder.Property(entry => entry.ActorPrincipalType)
            .HasColumnName("actor_principal_type")
            .HasMaxLength(AuditEntry.CodeMaxLength);
        builder.Property(entry => entry.ActorSubject)
            .HasColumnName("actor_subject")
            .HasMaxLength(AuditEntry.IdentifierMaxLength)
            .HasComment("Personal data (the actor's sub).");
        builder.Property(entry => entry.ActorClientId)
            .HasColumnName("actor_client_id")
            .HasMaxLength(AuditEntry.IdentifierMaxLength);
        builder.Property(entry => entry.Outcome).HasColumnName("outcome").HasMaxLength(AuditEntry.CodeMaxLength);
        builder.Property(entry => entry.ErrorCode).HasColumnName("error_code").HasMaxLength(AuditEntry.ErrorCodeMaxLength);
        builder.Property(entry => entry.OccurredAt).HasColumnName("occurred_at");
        builder.Property(entry => entry.TraceId).HasColumnName("trace_id").HasMaxLength(AuditEntry.TraceIdLength);
        builder.Property(entry => entry.RecordedAt).HasColumnName("recorded_at");

        builder.HasIndex(entry => entry.OperationId).HasDatabaseName(OperationIndexName);
    }
}
