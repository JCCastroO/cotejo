using System.Reflection;
using Cotejo.ArchitectureTests.Fixtures.ForbiddenAuditAccess.Clean;
using Cotejo.ArchitectureTests.Fixtures.ForbiddenAuditAccess.Deleting;
using Cotejo.ArchitectureTests.Fixtures.ForbiddenAuditAccess.TenantFacing;
using Cotejo.ArchitectureTests.Rules;
using Cotejo.Application.Audit;
using Cotejo.Domain.Audit;

namespace Cotejo.ArchitectureTests;

/// <summary>
/// Issue #134, ADR-0013 resolved questions and ADR-0014 section 8: the audit trail is append-only (no deletion path, so
/// no entry younger than one year can be removed) and no tenant-facing code reads it, including for the tenant an
/// event names. The database-level guard is tested on PostgreSQL in <c>Cotejo.Data.IntegrationTests</c>.
/// </summary>
public class AuditTrailRulesTests
{
    private static readonly string[] AuditNamespaces = ["Cotejo.Domain.Audit", "Cotejo.Application.Audit", "Cotejo.Data.Audit"];

    private static readonly string[] DeleteNames =
        ["Remove", "RemoveRange", "ExecuteDelete", "ExecuteDeleteAsync", "ExecuteUpdate", "ExecuteUpdateAsync", "Update", "UpdateRange", "Truncate"];

    public static TheoryData<string> OtherSourceProjects =>
        new([LayerGraph.Domain, LayerGraph.Application, LayerGraph.Data, LayerGraph.Cache, LayerGraph.Transport, LayerGraph.Identity, LayerGraph.ServiceDefaults]);

    private static bool IsAuditNamespace(string? ns) => AuditNamespaces.Any(root => NamespaceSet.Contains(root, ns));

    [Fact]
    public void The_audit_repository_port_and_implementation_have_no_remove_update_or_clear_member()
    {
        var port = typeof(IAuditEntryRepository);
        var implementation = typeof(Cotejo.Data.Audit.AuditModule).Assembly.GetType("Cotejo.Data.Audit.AuditEntryRepository")!;

        foreach (var type in new[] { port, implementation })
        {
            type.GetMethods(BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.Static | BindingFlags.DeclaredOnly)
                .Select(method => method.Name)
                .Should().NotContain(name => DeleteNames.Any(forbidden => name.Contains(forbidden, StringComparison.OrdinalIgnoreCase))
                        || name.Contains("Delete", StringComparison.OrdinalIgnoreCase)
                        || name.Contains("Purge", StringComparison.OrdinalIgnoreCase)
                        || name.Contains("Clear", StringComparison.OrdinalIgnoreCase),
                    "{0} must stay append-only", type.Name);
        }

        port.GetMethods().Select(method => method.Name).Should().BeEquivalentTo(["Add", "ListOperationsAsync"]);
    }

    [Theory]
    [InlineData("Cotejo.Domain.Audit", LayerGraph.Domain)]
    [InlineData("Cotejo.Application.Audit", LayerGraph.Application)]
    [InlineData("Cotejo.Data.Audit", LayerGraph.Data)]
    public void The_audit_slices_never_call_a_delete_or_update_api(string audit, string project) =>
        TypeDependencyRules.ShouldNotCallMembers(
            Assembly.Load(new AssemblyName(project)),
            IsDeleteCall,
            "not delete or update audit entries (ADR-0013: kept at least one year)",
            audit);

    [Fact]
    public void The_delete_rule_flags_each_way_of_removing_an_entry()
    {
        foreach (var fixture in new[] { typeof(DeletesAnEntryThroughTheContext), typeof(DeletesAnEntryThroughTheSet), typeof(DeletesEntriesInBulk) })
        {
            var act = () => TypeDependencyRules.ShouldNotCallMembers(
                fixture.Assembly, IsDeleteCall, "not delete audit entries", fixture.Namespace!);

            act.Should().Throw<Exception>().Which.Message.Should().Contain(fixture.Name);
        }
    }

    [Fact]
    public void The_delete_rule_accepts_adding_an_entry() =>
        TypeDependencyRules.ShouldNotCallMembers(
            typeof(OnlyAddsAnEntry).Assembly,
            (declaring, member) => IsDeleteCall(declaring, member) && member.Contains("Add", StringComparison.Ordinal),
            "not delete audit entries",
            typeof(OnlyAddsAnEntry).Namespace!);

    [Fact]
    public void No_type_of_the_Api_depends_on_an_audit_type()
    {
        // The Api hosts every tenant-facing endpoint (ADR-0013 section 8); none may read the audit trail.
        TypeDependencyRules.ShouldNotDependOnTypes(
            Assembly.Load(new AssemblyName(LayerGraph.Api)),
            (_, target) => IsAuditNamespace(target.Namespace?.FullName) ? target.FullName : null,
            "not read the audit trail: no tenant-facing endpoint may reach AuditEntry");
    }

    [Theory]
    [MemberData(nameof(OtherSourceProjects))]
    public void Outside_the_audit_slices_only_the_module_registration_touches_audit_types(string project) =>
        TypeDependencyRules.ShouldNotDependOnTypes(
            Assembly.Load(new AssemblyName(project)),
            (source, target) =>
                IsAuditNamespace(target.Namespace?.FullName)
                && !IsAuditNamespace(source.Namespace?.FullName)
                && target.Name != "AuditModule"
                    ? target.FullName
                    : null,
            "reach the audit trail only through the AuditModule registration");

    [Fact]
    public void The_tenant_facing_rule_fails_on_a_handler_or_contract_that_touches_the_trail()
    {
        foreach (var fixture in new[] { typeof(TenantFacingHandlerReadingTheTrail), typeof(TenantFacingContractExposingAnEntry) })
        {
            var act = () => TypeDependencyRules.ShouldNotDependOnTypes(
                fixture.Assembly,
                (_, target) => IsAuditNamespace(target.Namespace?.FullName) ? target.FullName : null,
                "not read the audit trail",
                fixture.Namespace!);

            act.Should().Throw<Exception>().Which.Message.Should().Contain(fixture.Name);
        }
    }

    [Fact]
    public void The_tenant_facing_rule_accepts_code_that_does_not_touch_the_trail() =>
        TypeDependencyRules.ShouldNotDependOnTypes(
            typeof(TenantFacingHandlerWithoutAudit).Assembly,
            (_, target) =>
                IsAuditNamespace(target.Namespace?.FullName)
                    ? target.FullName
                    : null,
            "not read the audit trail",
            typeof(TenantFacingHandlerWithoutAudit).Namespace!);

    private static bool IsDeleteCall(string declaringType, string member) =>
        (declaringType.StartsWith("Microsoft.EntityFrameworkCore", StringComparison.Ordinal) || declaringType.StartsWith("Npgsql", StringComparison.Ordinal))
        && DeleteNames.Any(name => member.StartsWith(name + "(", StringComparison.Ordinal) || member.StartsWith(name + "<", StringComparison.Ordinal));
}
