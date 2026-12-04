namespace Cotejo.ArchitectureTests.Fixtures.ForbiddenVersion7Call;

/// <summary>
/// Stands in for a type that creates ids itself instead of going through
/// <c>Cotejo.Domain.Abstractions.EntityId</c>. The violation-proof tests point the real rule at
/// this namespace and expect it to fail.
/// </summary>
internal sealed class TypeCallingCreateVersion7
{
    public static Guid NewId() => Guid.CreateVersion7();

    public static Guid NewIdAt(DateTimeOffset timestamp) => Guid.CreateVersion7(timestamp);
}
