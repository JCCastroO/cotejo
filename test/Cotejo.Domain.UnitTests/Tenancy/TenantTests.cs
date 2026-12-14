using Cotejo.Domain.Abstractions;
using Cotejo.Domain.Results;
using Cotejo.Domain.Tenancy;

namespace Cotejo.Domain.UnitTests.Tenancy;

/// <summary>Issue #139, ADR-0014 section 4: the Tenant aggregate and its status transitions.</summary>
public class TenantTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 14, 10, 0, 0, TimeSpan.Zero);
    private static readonly Cnpj ValidCnpj = Cnpj.Create("11222333000181").Value;

    private static Tenant NewTenant(string legalName = "Acme Ltda") =>
        Tenant.Create(EntityId.New(), legalName, ValidCnpj, Now).Value;

    private static Tenant InStatus(TenantStatus status)
    {
        var tenant = NewTenant();
        switch (status)
        {
            case TenantStatus.Active:
                tenant.Activate(Now);
                break;
            case TenantStatus.Suspended:
                tenant.Activate(Now);
                tenant.Suspend();
                break;
        }

        return tenant;
    }

    [Fact]
    public void Create_starts_Pending_with_the_given_id_and_creation_time()
    {
        var id = EntityId.New();

        var tenant = Tenant.Create(id, "  Acme Ltda  ", ValidCnpj, Now).Value;

        tenant.Id.Should().Be(id);
        tenant.LegalName.Should().Be("Acme Ltda");
        tenant.Cnpj.Should().Be(ValidCnpj);
        tenant.Status.Should().Be(TenantStatus.Pending);
        tenant.CreatedAt.Should().Be(Now);
        tenant.ActivatedAt.Should().BeNull();
    }

    [Fact]
    public void Tenant_is_not_tenant_owned() =>
        typeof(ITenantOwned).IsAssignableFrom(typeof(Tenant)).Should().BeFalse();

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    public void Create_rejects_a_blank_legal_name(string? name) =>
        AssertInvalidName(name);

    [Fact]
    public void Create_rejects_a_legal_name_over_200_characters_after_trimming() =>
        AssertInvalidName(new string('a', 201));

    [Fact]
    public void Create_accepts_a_legal_name_of_1_and_of_200_characters()
    {
        NewTenant("a").LegalName.Should().Be("a");
        NewTenant(new string('a', 200)).LegalName.Should().HaveLength(200);
        NewTenant("  " + new string('a', 200) + "  ").LegalName.Should().HaveLength(200);
    }

    [Fact]
    public void Create_rejects_an_empty_id()
    {
        var act = () => Tenant.Create(Guid.Empty, "Acme", ValidCnpj, Now);

        act.Should().Throw<ArgumentException>();
    }

    [Fact]
    public void Pending_to_Active_sets_the_status_and_the_activation_time()
    {
        var tenant = InStatus(TenantStatus.Pending);
        var later = Now.AddMinutes(5);

        var result = tenant.Activate(later);

        result.IsSuccess.Should().BeTrue();
        tenant.Status.Should().Be(TenantStatus.Active);
        tenant.ActivatedAt.Should().Be(later);
    }

    [Fact]
    public void Active_to_Suspended_and_back_to_Active_are_allowed_and_keep_the_first_activation_time()
    {
        var tenant = InStatus(TenantStatus.Active);

        tenant.Suspend().IsSuccess.Should().BeTrue();
        tenant.Status.Should().Be(TenantStatus.Suspended);

        tenant.Activate(Now.AddDays(1)).IsSuccess.Should().BeTrue();
        tenant.Status.Should().Be(TenantStatus.Active);
        tenant.ActivatedAt.Should().Be(Now);
    }

    [Theory]
    [InlineData(TenantStatus.Pending, "Suspend")]
    [InlineData(TenantStatus.Active, "Activate")]
    [InlineData(TenantStatus.Suspended, "Suspend")]
    public void Any_other_transition_returns_a_Conflict_and_changes_nothing(TenantStatus from, string action)
    {
        var tenant = InStatus(from);
        var activatedAt = tenant.ActivatedAt;

        var result = action == "Activate" ? tenant.Activate(Now.AddDays(2)) : tenant.Suspend();

        result.IsFailure.Should().BeTrue();
        result.Error.Kind.Should().Be(ErrorKind.Conflict);
        tenant.Status.Should().Be(from);
        tenant.ActivatedAt.Should().Be(activatedAt);
    }

    [Fact]
    public void Reactivate_takes_a_Suspended_tenant_back_to_Active_and_keeps_the_first_activation_time()
    {
        var tenant = InStatus(TenantStatus.Suspended);

        var result = tenant.Reactivate();

        result.IsSuccess.Should().BeTrue();
        tenant.Status.Should().Be(TenantStatus.Active);
        tenant.ActivatedAt.Should().Be(Now);
    }

    [Theory]
    [InlineData(TenantStatus.Pending)]
    [InlineData(TenantStatus.Active)]
    public void Reactivate_never_activates_a_Pending_tenant_and_refuses_an_Active_one(TenantStatus from)
    {
        var tenant = InStatus(from);

        var result = tenant.Reactivate();

        result.Error.Kind.Should().Be(ErrorKind.Conflict);
        result.Error.Code.Should().Be(Tenant.InvalidTransitionCode);
        tenant.Status.Should().Be(from);
        tenant.ActivatedAt.Should().Be(from == TenantStatus.Pending ? null : Now);
    }

    [Fact]
    public void Errors_and_ToString_never_carry_the_cnpj_or_the_legal_name()
    {
        var tenant = Tenant.Create(EntityId.New(), "Secret Name Ltda", ValidCnpj, Now).Value;

        var conflict = tenant.Suspend().Error;

        conflict.Message.Should().NotContain("Secret").And.NotContain("11222333");
        tenant.ToString().Should().NotContain("Secret").And.NotContain("11222333");
    }

    private static void AssertInvalidName(string? name)
    {
        var result = Tenant.Create(EntityId.New(), name, ValidCnpj, Now);

        result.IsFailure.Should().BeTrue();
        result.Error.Kind.Should().Be(ErrorKind.Validation);
        result.Error.Code.Should().Be(Tenant.LegalNameInvalidCode);
    }
}
