using System.Data;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;

namespace Cotejo.Data;

/// <summary>
/// Applies the <see cref="CotejoDbContext"/> migrations at runtime so that several instances migrating
/// the same database at the same time apply each migration once (ADR-0005 implementation note, task #32).
/// </summary>
/// <remarks>
/// <para>
/// EF Core's own migration lock is not enough with the Npgsql provider: it runs
/// <c>LOCK TABLE messaging."__EFMigrationsHistory" IN ACCESS EXCLUSIVE MODE</c> inside each migration's
/// transaction, so the lock is released when that migration commits. With two or more pending migrations,
/// a second instance then takes the lock, sees the next migration as pending and applies it together with
/// the first instance. A PostgreSQL <b>session</b> advisory lock, held on one connection for the whole run,
/// serializes complete runs instead: the instance that waits finds every migration applied and does nothing.
/// </para>
/// <para>
/// Every runtime migrate path must go through <see cref="MigrateCotejoDatabaseAsync"/>, never call
/// <c>Database.MigrateAsync()</c> directly. Migration bundles and SQL scripts applied by a deployment step do
/// not take this lock; they must not run concurrently with each other or with an instance that migrates.
/// </para>
/// </remarks>
public static class CotejoMigrations
{
    /// <summary>
    /// The key of the session advisory lock (<c>pg_advisory_lock(bigint)</c>): the ASCII bytes of
    /// <c>CotejoMg</c>. Never change it: instances with different keys would not exclude each other.
    /// </summary>
    public const long AdvisoryLockKey = 0x436F74656A6F4D67L;

    /// <summary>
    /// Opens the context's connection (unless it is already open), takes the session advisory lock
    /// <see cref="AdvisoryLockKey"/> (waiting while another instance holds it), applies the pending
    /// migrations, then releases the lock and closes the connection if it opened it.
    /// </summary>
    /// <remarks>
    /// The database must already exist: the lock needs a connection to it. If the connection breaks,
    /// PostgreSQL releases the lock with the session.
    /// </remarks>
    /// <exception cref="ArgumentNullException"><paramref name="database"/> is <see langword="null"/>.</exception>
    public static async Task MigrateCotejoDatabaseAsync(this DatabaseFacade database, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(database);

        var openedHere = database.GetDbConnection().State != ConnectionState.Open;
        if (openedHere)
        {
            await database.OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        }

        try
        {
            await database.ExecuteSqlAsync($"SELECT pg_advisory_lock({AdvisoryLockKey})", cancellationToken).ConfigureAwait(false);
            try
            {
                await database.MigrateAsync(cancellationToken).ConfigureAwait(false);
            }
            catch
            {
                await UnlockIgnoringErrorsAsync(database).ConfigureAwait(false);
                throw;
            }

            await UnlockAsync(database).ConfigureAwait(false);
        }
        finally
        {
            if (openedHere)
            {
                await database.CloseConnectionAsync().ConfigureAwait(false);
            }
        }
    }

    // Not cancellable: a lock left on a pooled connection would block every later run.
    private static Task UnlockAsync(DatabaseFacade database) =>
        database.ExecuteSqlAsync($"SELECT pg_advisory_unlock({AdvisoryLockKey})", CancellationToken.None);

    private static async Task UnlockIgnoringErrorsAsync(DatabaseFacade database)
    {
        try
        {
            await UnlockAsync(database).ConfigureAwait(false);
        }
#pragma warning disable CA1031 // The migration failure is already propagating and is the cause to report.
        catch (Exception)
#pragma warning restore CA1031
        {
            // A broken connection ends the session, and PostgreSQL releases the lock with it.
        }
    }
}
