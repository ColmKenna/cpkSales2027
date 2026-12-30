using Microsoft.EntityFrameworkCore.Diagnostics;

namespace Tests.Shared;

/// <summary>Runs an action just before each save, to stand in for another request that saves first.</summary>
internal sealed class BeforeSaveInterceptor(Func<Task> action) : SaveChangesInterceptor
{
    public override async ValueTask<InterceptionResult<int>> SavingChangesAsync(
        DbContextEventData eventData,
        InterceptionResult<int> result,
        CancellationToken cancellationToken = default)
    {
        await action();
        return result;
    }
}
