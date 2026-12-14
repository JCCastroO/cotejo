using Cotejo.Application.Tenancy;
using Cotejo.Domain.Tenancy;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Cotejo.Data.Tenancy;

/// <summary>
/// Maps <see cref="Tenant"/> to <c>tenancy.tenants</c> (ADR-0014 section 4). Table, column, key and index names are
/// explicit snake_case. <see cref="Tenant"/> is not tenant-owned: there is no <c>tenant_id</c> column and no query
/// filter. The only unique index besides the key is <c>ux_tenants_cnpj</c>, over every status; the legal name is not
/// unique.
/// </summary>
public sealed class TenantConfiguration : IEntityTypeConfiguration<Tenant>
{
    public const string TableName = "tenants";

    public const string CnpjIndexName = ITenantRepository.CnpjUniqueConstraintName;

    public void Configure(EntityTypeBuilder<Tenant> builder)
    {
        ArgumentNullException.ThrowIfNull(builder);

        builder.ToTable(TableName, TenancySchema.Name);

        builder.HasKey(tenant => tenant.Id).HasName("pk_tenants");
        builder.Ignore(tenant => tenant.DomainEvents);

        builder.Property(tenant => tenant.Id).HasColumnName("id").ValueGeneratedNever();
        builder.Property(tenant => tenant.LegalName).HasColumnName("legal_name").HasMaxLength(Tenant.LegalNameMaxLength);
        builder.Property(tenant => tenant.Cnpj)
            .HasColumnName("cnpj")
            .HasMaxLength(Cnpj.Length)
            .HasConversion(cnpj => cnpj.Value, value => Cnpj.Create(value).Value);
        builder.Property(tenant => tenant.Status).HasColumnName("status").HasMaxLength(16).HasConversion<string>();
        builder.Property(tenant => tenant.CreatedAt).HasColumnName("created_at");
        builder.Property(tenant => tenant.ActivatedAt).HasColumnName("activated_at");

        builder.HasIndex(tenant => tenant.Cnpj).IsUnique().HasDatabaseName(CnpjIndexName);
    }
}
