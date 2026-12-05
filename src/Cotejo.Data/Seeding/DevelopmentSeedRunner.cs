using Microsoft.EntityFrameworkCore;

namespace Cotejo.Data.Seeding;

/// <summary>
/// Runs every registered <see cref="IDevelopmentSeeder"/>, each in its own transaction inside
/// <c>Database.CreateExecutionStrategy()</c> (ADR-0005), so a transient failure re-runs that seeder only.
/// </summary>
internal static class DevelopmentSeedRunner
{
    public static async Task RunAsync(
        CotejoDbContext context,
        IEnumerable<IDevelopmentSeeder> seeders,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(seeders);

        foreach (var seeder in seeders)
        {
            await context.Database.CreateExecutionStrategy()
                .ExecuteAsync(
                    async ct =>
                    {
                        var transaction = await context.Database.BeginTransactionAsync(ct).ConfigureAwait(false);
                        await using (transaction.ConfigureAwait(false))
                        {
                            await seeder.SeedAsync(context, ct).ConfigureAwait(false);
                            await transaction.CommitAsync(ct).ConfigureAwait(false);
                        }
                    },
                    cancellationToken)
                .ConfigureAwait(false);
        }
    }
}
