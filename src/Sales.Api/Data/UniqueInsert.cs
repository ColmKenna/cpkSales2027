using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.ChangeTracking;

namespace Sales.Api.Data;

internal static class UniqueInsert
{
    /// <summary>
    ///     Saves a new row, or returns false when a unique index refuses it. The index decides, so two
    ///     requests that add the same row at once cannot both succeed.
    /// </summary>
    /// <param name="isDuplicateAsync">
    ///     Tells a duplicate from any other failure, which is not the caller's to correct and is thrown.
    /// </param>
    public static async Task<bool> TryInsertAsync(
        this OrderingDbContext db, object row, Func<Task<bool>> isDuplicateAsync, CancellationToken cancellationToken)
    {
        EntityEntry entry = db.Add(row);
        try
        {
            await db.SaveChangesAsync(cancellationToken);
            return true;
        }
        catch (DbUpdateException)
        {
            entry.State = EntityState.Detached;
            if (await isDuplicateAsync())
                return false;
            throw;
        }
    }
}
