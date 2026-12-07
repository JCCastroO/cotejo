namespace Cotejo.Application.Abstractions.Persistence;

/// <summary>
/// Minimal unit-of-work port (ADR-0006 section 6, ADR-0013 section 7). It commits, in one short transaction, whatever
/// the scope staged since the last commit, such as integration events enqueued through
/// <see cref="Messaging.IOutbox"/>. It never spans a call to another system: a handler that calls an external
/// service commits before the call and again after it. Implemented in <c>Cotejo.Data</c> on the scoped context.
/// </summary>
public interface IUnitOfWork
{
    /// <summary>Writes the staged changes in a transaction and commits it. Throws when the commit fails.</summary>
    Task CommitAsync(CancellationToken cancellationToken);
}
