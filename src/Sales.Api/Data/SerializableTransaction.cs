using System.Data;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;

namespace Sales.Api.Data;

internal static class SerializableTransaction
{
    /// <summary>
    ///     Makes a change that depends on what it reads. Nobody else can change that until the change is saved. When two
    ///     such changes block each other, one of them starts again, so the change must be safe to repeat.
    /// </summary>
    public static Task<TResult> InSerializableTransactionAsync<TResult>(
        this OrderingDbContext db, Func<CancellationToken, Task<TResult>> change, CancellationToken cancellationToken)
    {
        // A connection that retries does not allow a transaction outside its own strategy.
        IExecutionStrategy strategy = db.Database.CreateExecutionStrategy();
        return strategy.ExecuteAsync(
            async cancellation =>
            {
                // Rows from an attempt that failed must not be saved by this one.
                db.ChangeTracker.Clear();
                await using IDbContextTransaction transaction =
                    await db.Database.BeginTransactionAsync(IsolationLevel.Serializable, cancellation);
                TResult result = await change(cancellation);
                await transaction.CommitAsync(cancellation);
                return result;
            },
            cancellationToken);
    }
}
