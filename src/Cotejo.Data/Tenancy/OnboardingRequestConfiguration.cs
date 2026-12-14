using Cotejo.Domain.Tenancy;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Cotejo.Data.Tenancy;

/// <summary>
/// Maps <see cref="OnboardingRequest"/> to <c>tenancy.onboarding_requests</c> (ADR-0014 section 5). Like the tenant
/// registry it is not tenant-owned: the tenant query filter never applies. <c>tenant_id</c> is the id of the
/// tenant being created and has no foreign key, because a request rejected in step 1 names an id that never becomes
/// a tenant. The row has only the SHA-256 request hash, no personal data. Rows are kept at least 1 year, as long as
/// the audit; purging them is a follow-up.
/// </summary>
public sealed class OnboardingRequestConfiguration : IEntityTypeConfiguration<OnboardingRequest>
{
    public const string TableName = "onboarding_requests";

    public const string CallerKeyIndexName = "ux_onboarding_requests_caller_key";

    public const string TableComment =
        "Idempotency records of tenant onboarding (ADR-0014 section 5). Holds only the SHA-256 request hash, no "
        + "personal data. Retention: keep rows at least 1 year, as long as the audit; purging is a follow-up.";

    public void Configure(EntityTypeBuilder<OnboardingRequest> builder)
    {
        ArgumentNullException.ThrowIfNull(builder);

        builder.ToTable(TableName, TenancySchema.Name, table => table.HasComment(TableComment));

        builder.HasKey(request => request.Id).HasName("pk_onboarding_requests");
        builder.Ignore(request => request.DomainEvents);

        builder.Property(request => request.Id).HasColumnName("id").ValueGeneratedNever();
        builder.Property(request => request.CallerClientId)
            .HasColumnName("caller_client_id")
            .HasMaxLength(OnboardingRequest.CallerClientIdMaxLength);
        builder.Property(request => request.IdempotencyKey)
            .HasColumnName("idempotency_key")
            .HasMaxLength(OnboardingRequest.KeyMaxLength);
        builder.Property(request => request.RequestHash)
            .HasColumnName("request_hash")
            .HasMaxLength(OnboardingRequestHash.Length)
            .HasConversion(hash => hash.Value, value => OnboardingRequestHash.FromStored(value).Value);
        builder.Property(request => request.TenantId).HasColumnName("tenant_id");
        builder.Property(request => request.Status).HasColumnName("status").HasMaxLength(16).HasConversion<string>();
        builder.Property(request => request.KeycloakUserId)
            .HasColumnName("keycloak_user_id")
            .HasMaxLength(OnboardingRequest.KeycloakUserIdMaxLength);
        builder.Property(request => request.InviteSentAt).HasColumnName("invite_sent_at");
        builder.Property(request => request.LeaseUntil).HasColumnName("lease_until");
        builder.Property(request => request.CreatedAt).HasColumnName("created_at");
        builder.Property(request => request.CompletedAt).HasColumnName("completed_at");
        builder.Property(request => request.LastErrorCode)
            .HasColumnName("last_error_code")
            .HasMaxLength(OnboardingRequest.ErrorCodeMaxLength);

        builder.HasIndex(request => new { request.CallerClientId, request.IdempotencyKey })
            .IsUnique()
            .HasDatabaseName(CallerKeyIndexName);
    }
}
