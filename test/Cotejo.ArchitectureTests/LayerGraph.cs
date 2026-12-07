using Cotejo.ArchitectureTests.Rules;

namespace Cotejo.ArchitectureTests;

/// <summary>
/// The ADR-0004 project reference graph (with the ADR-0006 amendment) expressed as forbidden sets.
/// Everything not explicitly allowed is forbidden: every other Cotejo project, under src/ or test/.
/// </summary>
public static class LayerGraph
{
    public const string Domain = "Cotejo.Domain";
    public const string Application = "Cotejo.Application";
    public const string Data = "Cotejo.Data";
    public const string Cache = "Cotejo.Cache";
    public const string Transport = "Cotejo.Transport";
    public const string Identity = "Cotejo.Identity";
    public const string ServiceDefaults = "Cotejo.ServiceDefaults";
    public const string Api = "Cotejo.Api";
    public const string AppHost = "Cotejo.AppHost";

    /// <summary>ADR-0004 rule 3: framework/infrastructure packages never in Domain or Application.</summary>
    public static readonly NamePatterns InfrastructurePackages = new(
    [
        "Microsoft.EntityFrameworkCore*",
        "Npgsql*",
        "StackExchange.Redis",
        "RabbitMQ.Client",
        "Aspire.*",
    ]);

    /// <summary>Every Cotejo project except <paramref name="project"/> and <paramref name="allowed"/>.</summary>
    public static NamePatterns ForbiddenProjectsFor(string project, params string[] allowed) =>
        new(RepositoryLayout.SourceProjects.Keys
            .Concat(RepositoryLayout.TestProjects.Keys)
            .Where(name => !string.Equals(name, project, StringComparison.OrdinalIgnoreCase))
            .Where(name => !allowed.Contains(name, StringComparer.OrdinalIgnoreCase))
            .Order(StringComparer.Ordinal));
}
