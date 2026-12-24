using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;

namespace Sales.Api.Data;

internal static class UniqueInsert
{
    private const int DeadlockVictim = 1205;

    /// <summary>Adds a row, then saves as <see cref="TrySaveAsync" /> does.</summary>
    public static Task<bool> TryInsertAsync(
        this OrderingDbContext db, object row, Func<Task<bool>> isDuplicateAsync, CancellationToken cancellationToken)
    {
        db.Add(row);
        return db.TrySaveAsync(isDuplicateAsync, cancellationToken);
    }

    /// <summary>
    ///     Saves the tracked changes, or returns false when a unique index refuses them.
    ///     The index decides, so two requests that save the same value at once cannot both succeed.
    /// </summary>
    /// <param name="isDuplicateAsync">
    ///     Tells a duplicate from any other failure, which is not the caller's to correct and is thrown.
    /// </param>
    public static async Task<bool> TrySaveAsync(
        this OrderingDbContext db, Func<Task<bool>> isDuplicateAsync, CancellationToken cancellationToken)
    {
        try
        {
            await db.SaveChangesAsync(cancellationToken);
            return true;
        }
        // A deadlock says nothing about the row, and has already ended any transaction that the check could use.
        catch (DbUpdateException exception)
            when (exception.InnerException is not SqlException { Number: DeadlockVictim })
        {
            // Nothing that was refused may be saved later.
            db.ChangeTracker.Clear();
            if (await isDuplicateAsync())
                return false;
            throw;
        }
    }
}
