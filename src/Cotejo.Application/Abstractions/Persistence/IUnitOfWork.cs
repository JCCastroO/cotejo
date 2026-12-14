namespace Cotejo.Application.Abstractions.Persistence;

/// <summary>
/// Minimal unit-of-work port (ADR-0006 section 6, ADR-0013 section 7): commits what the current DI scope staged
/// (repository changes and outbox rows) in one transaction. The Data implementation runs it inside the context's
/// execution strategy (ADR-0005).
/// </summary>
/// <remarks>
/// A caller that must not hold a transaction across a slow external call (the credential operations, ADR-0013) commits
/// once before the call and once after it, each commit being its own short transaction.
/// </remarks>
public interface IUnitOfWork
{
    /// <summary>Writes the staged changes and outbox rows of the scope atomically.</summary>
    Task CommitAsync(CancellationToken cancellationToken);
}
