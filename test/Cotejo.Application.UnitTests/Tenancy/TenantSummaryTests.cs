using Cotejo.Application.Abstractions.Telemetry;
using Cotejo.Application.Tenancy;
using Cotejo.Domain.Abstractions;
using Cotejo.Domain.Tenancy;

namespace Cotejo.Application.UnitTests.Tenancy;

/// <summary>Issue #139, ADR-0010 section 10 and ADR-0014 section 4: the legal name and the CNPJ are Personal in logs.</summary>
public sealed class TenantSummaryTests
{
    [Theory]
    [InlineData(nameof(TenantSummary.LegalName))]
    [InlineData(nameof(TenantSummary.Cnpj))]
    public void Legal_name_and_cnpj_are_classified_Personal(string property) =>
        typeof(TenantSummary).GetProperty(property)!
            .GetCustomAttributes(typeof(PersonalAttribute), inherit: true)
            .Should().ContainSingle();

    [Fact]
    public void The_tenant_id_is_classified_Financial() =>
        typeof(TenantSummary).GetProperty(nameof(TenantSummary.Id))!
            .GetCustomAttributes(typeof(FinancialAttribute), inherit: true)
            .Should().ContainSingle();

    [Fact]
    public void From_copies_the_tenant_fields()
    {
        var cnpj = Cnpj.Create("11.222.333/0001-81").Value;
        var tenant = Tenant.Create(EntityId.New(), " Acme ", cnpj, DateTimeOffset.UnixEpoch).Value;

        var summary = TenantSummary.From(tenant);

        summary.Should().Be(new TenantSummary(tenant.Id, "Acme", "11222333000181", TenantStatus.Pending));
    }
}
