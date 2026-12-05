namespace Cotejo.Data.Seeding;

/// <summary>
/// Seeds Development data into <see cref="CotejoDbContext"/>'s database (ADR-0008 section 9, task #56).
/// Implementations insert fixed-id rows with raw <c>INSERT ... ON CONFLICT DO NOTHING</c> (never tracked EF
/// entities), so re-runs and concurrent instances are no-ops. The runner calls each seeder inside its own
/// transaction; a seeder writes only its own schema, event names and consumer names, never adds due-pending
/// outbox rows, and does not depend on the order of other seeders. This namespace references no module.
/// </summary>
internal interface IDevelopmentSeeder
{
    /// <summary>A stable name, used in logs.</summary>
    string Name { get; }

    Task SeedAsync(CotejoDbContext context, CancellationToken cancellationToken);
}
