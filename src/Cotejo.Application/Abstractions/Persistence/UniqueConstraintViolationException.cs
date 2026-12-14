namespace Cotejo.Application.Abstractions.Persistence;

/// <summary>
/// Thrown by <see cref="IUnitOfWork.CommitAsync"/> when the database rejected the commit with a unique violation
/// (PostgreSQL <c>23505</c>). The violation aborted the transaction, so nothing of the commit was written, and the
/// implementation has already discarded the staged changes: the caller may stage a different change and commit
/// again in a new transaction. The message and the inner exception deliberately carry no key values, which can be
/// Personal data (ADR-0010); only the constraint name is exposed.
/// </summary>
public sealed class UniqueConstraintViolationException : Exception
{
    /// <summary>Creates the exception for the violated unique index or constraint.</summary>
    /// <param name="constraintName">The index or constraint name, for example <c>ux_tenants_cnpj</c>; empty when unknown.</param>
    public UniqueConstraintViolationException(string constraintName)
        : base("A unique constraint was violated.") =>
        ConstraintName = constraintName ?? string.Empty;

    /// <summary>The violated index or constraint name; empty when the database did not report it.</summary>
    public string ConstraintName { get; }
}
