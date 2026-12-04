namespace Cotejo.ArchitectureTests.Rules;

/// <summary>
/// A set of project, package or assembly names. An entry ending in <c>*</c> is a prefix pattern
/// (<c>Aspire.*</c>, <c>Npgsql*</c>); any other entry is an exact name. Matching ignores case,
/// like NuGet package IDs.
/// </summary>
public sealed class NamePatterns
{
    private readonly string[] _patterns;

    public NamePatterns(IEnumerable<string> patterns)
    {
        ArgumentNullException.ThrowIfNull(patterns);

        _patterns = [.. patterns];
    }

    public IReadOnlyList<string> Patterns => _patterns;

    public bool Matches(string name) => _patterns.Any(pattern => Matches(pattern, name));

    public override string ToString() => string.Join(", ", _patterns);

    private static bool Matches(string pattern, string name) =>
        pattern.EndsWith('*')
            ? name.StartsWith(pattern[..^1], StringComparison.OrdinalIgnoreCase)
            : string.Equals(pattern, name, StringComparison.OrdinalIgnoreCase);
}
