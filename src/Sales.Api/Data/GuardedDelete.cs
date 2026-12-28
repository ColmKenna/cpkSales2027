using Microsoft.EntityFrameworkCore;

namespace Sales.Api.Data;

internal static class GuardedDelete
{
    /// <summary>Let the foreign keys decide, then report a concurrent deletion or a newly added reference.</summary>
    internal static async Task<TResult> DeleteIfUnusedAsync<TEntity, TResult>(
        this OrderingDbContext db,
        IQueryable<TEntity> rows,
        Func<Task<bool>> inUse,
        Func<TEntity, TResult> deleted,
        TResult notFound,
        TResult referenced,
        CancellationToken token) where TEntity : class
    {
        // Tracked dependants can reject the removal before it reaches the database.
        db.ChangeTracker.Clear();
        TEntity? row = await rows.SingleOrDefaultAsync(token);
        if (row is null)
            return notFound;

        db.Remove(row);
        try
        {
            await db.SaveChangesAsync(token);
        }
        catch (DbUpdateException exception)
        {
            db.ChangeTracker.Clear();
            if (exception is DbUpdateConcurrencyException)
                return notFound;
            if (await inUse())
                return referenced;
            throw;
        }

        return deleted(row);
    }
}
