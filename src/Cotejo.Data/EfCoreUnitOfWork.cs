using Cotejo.Application.Abstractions.Persistence;
using Microsoft.EntityFrameworkCore;

namespace Cotejo.Data;

/// <summary>
/// <see cref="IUnitOfWork"/> on the scoped <see cref="CotejoDbContext"/>: one <c>SaveChanges</c> (one transaction) inside
/// the context's execution strategy (ADR-0005). It commits the repository changes and the outbox rows the scope staged.
/// </summary>
internal sealed class EfCoreUnitOfWork(CotejoDbContext context) : IUnitOfWork
{
    public Task CommitAsync(CancellationToken cancellationToken) =>
        context.Database.CreateExecutionStrategy()
            .ExecuteAsync(ct => context.SaveChangesAsync(ct), cancellationToken);
}
