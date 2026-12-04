using Cotejo.ArchitectureTests.Rules;

namespace Cotejo.ArchitectureTests;

/// <summary>The namespace logic behind the module rules, on the real catalogue and matrix.</summary>
public class ModuleBoundariesTests
{
    [Theory]
    [InlineData("Cotejo.Application.Reconciliation", true)]
    [InlineData("Cotejo.Application.Reconciliation.Engine", true)]
    [InlineData("Cotejo.Domain.Reconciliation", true)]
    [InlineData("Cotejo.Data.Reconciliation", true)]
    [InlineData("Cotejo.Application.Reconciliation.IntegrationEvents", true)]
    [InlineData("Cotejo.Application.Ingestion.IntegrationEvents", false)]
    [InlineData("Cotejo.Application.Ingestion.IntegrationEvents.V2", false)]
    [InlineData("Cotejo.Application.Ingestion", true)]
    [InlineData("Cotejo.Domain.Ingestion.IntegrationEvents", true)]
    [InlineData("Cotejo.Application.Ledger.Charges", false)]
    [InlineData("Cotejo.Application.ReconciliationReports", false)]
    [InlineData("Cotejo.Domain.Abstractions", false)]
    [InlineData("Cotejo.Application.Modules", false)]
    public void Ledger_forbidden_set_follows_the_matrix(string ns, bool forbidden) =>
        ModuleGraph.Boundaries.ForbiddenFor("Ledger", allowMatrixIntegrationEvents: true)
            .Forbids(ns).Should().Be(forbidden);

    [Fact]
    public void Data_forbidden_set_has_no_integration_events_exception() =>
        ModuleGraph.Boundaries.ForbiddenFor("Ledger", allowMatrixIntegrationEvents: false)
            .Forbids("Cotejo.Application.Ingestion.IntegrationEvents").Should().BeTrue();

    [Theory]
    [InlineData("Cotejo.Domain.Ledger", "Ledger")]
    [InlineData("Cotejo.Application.Contracts.IntegrationEvents", "Contracts")]
    [InlineData("Cotejo.Data.Audit", "Audit")]
    [InlineData("Cotejo.Application.Modules", null)]
    [InlineData("Cotejo.Domain.Results", null)]
    [InlineData(null, null)]
    public void ModuleOf_finds_the_module_slice(string? ns, string? module) =>
        ModuleGraph.Boundaries.ModuleOf(ns).Should().Be(module);

    [Fact]
    public void FindCycle_reports_a_cycle()
    {
        var matrix = new Dictionary<string, string[]>
        {
            ["A"] = ["B"],
            ["B"] = ["C"],
            ["C"] = ["A"],
        };

        ModuleBoundaries.FindCycle(matrix).Should().Equal("A", "B", "C", "A");
    }
}
