using System.Reflection;
using Cotejo.ArchitectureTests.Rules;

namespace Cotejo.ArchitectureTests;

/// <summary>
/// Issue #123, ADR-0012 section 1: handlers reach the tenant through <c>ITenantContext</c> only, so Application
/// stays free of ASP.NET Core, and the tenant seam is part of the shared kernel (no module reference).
/// </summary>
public class TenantContextRulesTests
{
    private const string MultiTenancy = "Cotejo.Application.Abstractions.MultiTenancy";

    private static Assembly Application => Assembly.Load(new AssemblyName(LayerGraph.Application));

    [Fact]
    public void Application_has_no_Microsoft_AspNetCore_IHttpContextAccessor_or_ClaimsPrincipal_usage() =>
        TypeDependencyRules.ShouldNotDependOnNamespaces(
            Application,
            LayerGraph.Application,
            // Microsoft.AspNetCore.* covers IHttpContextAccessor (Microsoft.AspNetCore.Http); ClaimsPrincipal is
            // System.Security.Claims.
            new NamespaceSet(["Microsoft.AspNetCore", "System.Security.Claims"]),
            "ADR-0012 section 1: the tenant is resolved at the Api edge; Application sees ITenantContext only");

    [Fact]
    public void Application_references_no_ASP_NET_Core_framework_or_package()
    {
        var referenced = Application.GetReferencedAssemblies().Select(name => name.Name!).ToList();

        referenced.Should().NotContain(name => name.StartsWith("Microsoft.AspNetCore", StringComparison.Ordinal));
    }

    [Fact]
    public void MultiTenancy_namespace_has_ITenantContext_and_its_setter()
    {
        var types = Application.GetTypes().Where(t => t.Namespace == MultiTenancy).Select(t => t.Name).ToList();

        types.Should().Contain(["ITenantContext", "ITenantContextSetter"]);
    }

    [Fact]
    public void MultiTenancy_namespace_references_no_module_and_no_outer_layer() =>
        TypeDependencyRules.ShouldNotDependOnNamespaces(
            Application,
            MultiTenancy,
            new NamespaceSet(
            [
                .. ModuleGraph.Boundaries.AllModuleNamespaces().Forbidden,
                "Cotejo.Api",
                "Cotejo.Data",
                "Cotejo.Cache",
                "Cotejo.Transport",
                "Cotejo.Identity",
                "Microsoft.AspNetCore",
                "Microsoft.EntityFrameworkCore",
            ]),
            "ADR-0006 section 2 and ADR-0012 section 1: the tenant seam is shared kernel");
}
