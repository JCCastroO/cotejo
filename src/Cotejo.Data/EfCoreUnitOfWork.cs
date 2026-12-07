using Cotejo.Application.Abstractions.Persistence;
using Microsoft.EntityFrameworkCore;

namespace Cotejo.Data;

/// <summary>
/// The <see cref="IUnitOfWork"/> on the scoped <see cref="CotejoDbContext"/> (ADR-0013 section 7): one short
/// transaction inside <c>CreateExecutionStrategy()</c> (ADR-0005), so the outbox rows staged since the last commit
/// are written atomically and a transient failure retries the whole unit.
/// </summary>
internal sealed class EfCoreUnitOfWork(CotejoDbContext dbContext) : IUnitOfWork
{
    public Task CommitAsync(CancellationToken cancellationToken) =>
        dbContext.Database.CreateExecutionStrategy().ExecuteAsync(
            async ct =>
            {
                var transaction = await dbContext.Database.BeginTransactionAsync(ct).ConfigureAwait(false);
                await using (transaction.ConfigureAwait(false))
                {
                    await dbContext.SaveChangesAsync(ct).ConfigureAwait(false);
                    await transaction.CommitAsync(ct).ConfigureAwait(false);
                }
            },
            cancellationToken);
}
