namespace Cotejo.ArchitectureTests.Rules;

/// <summary>
/// csproj-level rules of ADR-0004 (project and package references), parameterised by the
/// forbidden set so the same rule runs against the real csproj files and against fixtures.
/// </summary>
public static class CsprojRules
{
    public static void ShouldNotReferenceProjects(string csprojPath, NamePatterns forbidden) =>
        ShouldNotReferenceProjects(CsprojFile.Load(csprojPath), forbidden);

    public static void ShouldNotReferenceProjects(CsprojFile project, NamePatterns forbidden)
    {
        ArgumentNullException.ThrowIfNull(project);
        ArgumentNullException.ThrowIfNull(forbidden);

        var offending = project.ProjectReferences.Where(forbidden.Matches).ToList();

        offending.Should().BeEmpty(
            "ADR-0004 forbids a ProjectReference from {0} to any of [{1}], but {0} references [{2}]",
            project.ProjectName,
            forbidden,
            string.Join(", ", offending));
    }

    public static void ShouldNotReferencePackages(string csprojPath, NamePatterns forbidden) =>
        ShouldNotReferencePackages(CsprojFile.Load(csprojPath), forbidden);

    public static void ShouldNotReferencePackages(CsprojFile project, NamePatterns forbidden)
    {
        ArgumentNullException.ThrowIfNull(project);
        ArgumentNullException.ThrowIfNull(forbidden);

        var offending = project.PackageReferences.Where(forbidden.Matches).ToList();

        offending.Should().BeEmpty(
            "ADR-0004 forbids a PackageReference from {0} to any of [{1}], but {0} references [{2}]",
            project.ProjectName,
            forbidden,
            string.Join(", ", offending));
    }

    public static void ShouldHaveNoPackageReferences(string csprojPath) =>
        ShouldHaveNoPackageReferences(CsprojFile.Load(csprojPath));

    /// <summary>
    /// Also used for <c>Directory.Build.props</c>/<c>.targets</c> and <c>Directory.Packages.props</c>,
    /// which inject packages into every project below them through <c>PackageReference</c> or
    /// <c>GlobalPackageReference</c> items.
    /// </summary>
    public static void ShouldHaveNoPackageReferences(CsprojFile project)
    {
        ArgumentNullException.ThrowIfNull(project);

        project.PackageReferences.Should().BeEmpty(
            "ADR-0004 rule 2 forbids packages in {0} unless an ADR accepts one, but {0} references [{1}]",
            project.ProjectName,
            string.Join(", ", project.PackageReferences));
    }
}
