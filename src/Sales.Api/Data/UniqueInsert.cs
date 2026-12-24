using Microsoft.EntityFrameworkCore;

namespace Sales.Api.Data;

internal static class UniqueInsert
{
    /// <summary>
    ///     Saves a new row and any changes tracked with it, or returns false when a unique index refuses it.
    ///     The index decides, so two requests that add the same row at once cannot both succeed.
    /// </summary>
    /// <param name="isDuplicateAsync">
    ///     Tells a duplicate from any other failure, which is not the caller's to correct and is thrown.
    /// </param>
    public static async Task<bool> TryInsertAsync(
        this OrderingDbContext db, object row, Func<Task<bool>> isDuplicateAsync, CancellationToken cancellationToken)
    {
        db.Add(row);
        try
        {
            await db.SaveChangesAsync(cancellationToken);
            return true;
        }
        catch (DbUpdateException)
        {
            // Nothing that was refused may be saved later.
            db.ChangeTracker.Clear();
            if (await isDuplicateAsync())
                return false;
            throw;
        }
    }
}
