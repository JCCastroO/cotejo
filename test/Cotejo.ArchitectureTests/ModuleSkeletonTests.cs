using System.Reflection;
using Cotejo.Application.Modules;

namespace Cotejo.ArchitectureTests;

/// <summary>
/// Issue #25: every module of spec 0001 has its ADR-0006 root namespace in Domain, Application and
/// Data, anchored by a public <c>&lt;Module&gt;Module</c> type, and the module catalogue lives outside
/// the shared kernel.
/// </summary>
public class ModuleSkeletonTests
{
    private static readonly string[] Modules =
        ["Tenancy", "Contracts", "Ingestion", "Ledger", "Reconciliation", "Closing", "Insights", "Audit"];

    private static readonly string[] SharedKernelNamespaces =
        ["Cotejo.Domain.Results", "Cotejo.Domain.Abstractions", "Cotejo.Application.Abstractions"];

    public static TheoryData<string, string> LayerModules
    {
        get
        {
            var data = new TheoryData<string, string>();
            foreach (var layer in new[] { LayerGraph.Domain, LayerGraph.Application, LayerGraph.Data })
            {
                foreach (var module in Modules)
                {
                    data.Add(layer, module);
                }
            }

            return data;
        }
    }

    [Theory]
    [MemberData(nameof(LayerModules))]
    public void Module_root_namespace_has_a_public_marker_type(string layer, string module)
    {
        var assembly = Assembly.Load(new AssemblyName(layer));

        var marker = assembly.GetType($"{layer}.{module}.{module}Module");

        marker.Should().NotBeNull("ADR-0006 section 1 requires the {0}.{1} namespace", layer, module);
        marker!.IsPublic.Should().BeTrue();
    }

    [Fact]
    public void Identity_has_a_public_Tenancy_slice_marker()
    {
        var marker = Assembly.Load(new AssemblyName(LayerGraph.Identity))
            .GetType($"{LayerGraph.Identity}.Tenancy.TenancyModule");

        marker.Should().NotBeNull("ADR-0013 section 1 puts the adapter in Cotejo.Identity.Tenancy");
        marker!.IsPublic.Should().BeTrue();
    }

    [Theory]
    [InlineData(typeof(ModuleDescriptor))]
    [InlineData(typeof(ModuleLayer))]
    public void Catalogue_types_live_outside_the_shared_kernel(Type type) =>
        SharedKernelNamespaces.Should().NotContain(
            ns => type.Namespace == ns || type.Namespace!.StartsWith(ns + ".", StringComparison.Ordinal));
}
