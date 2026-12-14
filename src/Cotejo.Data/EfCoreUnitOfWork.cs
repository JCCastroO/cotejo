using Cotejo.Application.Abstractions.Persistence;
using Microsoft.EntityFrameworkCore;
using Npgsql;

namespace Cotejo.Data;

/// <summary>
/// <see cref="IUnitOfWork"/> on the scoped <see cref="CotejoDbContext"/>: one <c>SaveChanges</c> (one transaction) inside
/// the context's execution strategy (ADR-0005). It commits the repository changes and the outbox rows the scope staged.
/// </summary>
/// <remarks>
/// A unique violation (<c>23505</c>) aborts the PostgreSQL transaction (ADR-0008). It is reported as
/// <see cref="UniqueConstraintViolationException"/> after the change tracker is cleared, so the failed rows are not
/// written again by the next commit of the scope.
/// </remarks>
internal sealed class EfCoreUnitOfWork(CotejoDbContext context) : IUnitOfWork
{
    public async Task CommitAsync(CancellationToken cancellationToken)
    {
        try
        {
            await context.Database.CreateExecutionStrategy()
                .ExecuteAsync(ct => context.SaveChangesAsync(ct), cancellationToken)
                .ConfigureAwait(false);
        }
        catch (DbUpdateException exception) when (exception.InnerException is PostgresException
        {
            SqlState: PostgresErrorCodes.UniqueViolation,
        } violation)
        {
            context.ChangeTracker.Clear();
            throw new UniqueConstraintViolationException(violation.ConstraintName ?? string.Empty);
        }
    }
}
