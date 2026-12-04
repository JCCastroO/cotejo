namespace Cotejo.ArchitectureTests.Rules;

/// <summary>
/// A set of forbidden namespaces with allowed exceptions. A namespace entry covers itself and every
/// namespace below it (<c>Cotejo.Application.Ledger</c> covers <c>Cotejo.Application.Ledger.Charges</c>
/// but not <c>Cotejo.Application.LedgerX</c>). An exception wins over a forbidden entry.
/// </summary>
public sealed class NamespaceSet
{
    private readonly string[] _forbidden;
    private readonly string[] _allowed;

    public NamespaceSet(IEnumerable<string> forbidden, IEnumerable<string>? allowed = null)
    {
        ArgumentNullException.ThrowIfNull(forbidden);

        _forbidden = [.. forbidden.Distinct().Order(StringComparer.Ordinal)];
        _allowed = [.. (allowed ?? []).Distinct().Order(StringComparer.Ordinal)];
    }

    public IReadOnlyList<string> Forbidden => _forbidden;

    public IReadOnlyList<string> Allowed => _allowed;

    public bool Forbids(string? ns) =>
        _forbidden.Any(root => Contains(root, ns)) && !_allowed.Any(root => Contains(root, ns));

    /// <summary>True when <paramref name="ns"/> is <paramref name="root"/> or a namespace below it.</summary>
    public static bool Contains(string root, string? ns) =>
        ns is not null
        && (ns == root || ns.StartsWith(root + ".", StringComparison.Ordinal));

    public override string ToString() =>
        _allowed.Length == 0
            ? $"[{string.Join(", ", _forbidden)}]"
            : $"[{string.Join(", ", _forbidden)}] except [{string.Join(", ", _allowed)}]";
}
